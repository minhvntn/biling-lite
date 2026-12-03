import { Injectable, OnModuleInit } from '@nestjs/common';
import { Cron, CronExpression } from '@nestjs/schedule';
import { ClosedReason, EventSource, Prisma } from '@prisma/client';
import { PrismaService } from '../prisma/prisma.service';
import { sendTelegramAlertIfEnabled } from '../settings/settings-telegram.service';

type RevenuePeriod = 'day' | 'week' | 'month' | 'year';
type DashboardPeriod = 'day' | 'week' | 'month' | 'year';
type PcRevenuePeriod = 'day' | 'week' | 'month' | 'year';

type TimeRange = {
  start: Date;
  endExclusive: Date;
};

type PaidServiceOrderRecord = {
  orderId: string;
  paidAt: Date;
  pcId: string;
  pcName: string | null;
  serviceItemId: string;
  serviceItemName: string;
  serviceItemCategory: string | null;
  quantity: number;
  lineTotal: number;
};

type DbStorageHistoryPoint = {
  date: string;
  sizeBytes: number;
};

type EffectiveClosedSession = {
  id: string;
  pcId: string;
  pcName: string;
  agentId: string;
  startedAt: Date;
  endedAt: Date | null;
  durationSeconds: number | null;
  billableMinutes: number | null;
  pricePerMinute: number;
  rawAmount: number;
  effectiveAmount: number;
  closedReason: ClosedReason | null;
  ownerKind: 'GUEST' | 'VIP' | 'MEMBER' | 'ADMIN';
  memberUsername: string | null;
  guestPrepaidAmount: number;
};

export type TransactionReportType =
  | 'SESSION'
  | 'TOPUP'
  | 'SERVICE'
  | 'WITHDRAW'
  | 'ADJUST'
  | 'GIFT'
  | 'TRANSFER';

export type TransactionReportItem = {
  id: string;
  transactionType: TransactionReportType;
  typeLabel: string;
  pcName: string;
  agentId: string;
  startedAt: string | null;
  endedAt: string | null;
  billableMinutes: number | null;
  amount: number;
  displayAmount: number;
  isNegative: boolean;
  isNonRevenue: boolean;
  statusLabel: string;
  reasonLabel: string;
  createdAt: string;
};

@Injectable()
export class ReportsService implements OnModuleInit {
  private static readonly WEBSITE_VISIT_EVENT_TYPE = 'website.visit';
  private static readonly WEBSITE_LOG_SETTINGS_EVENT_TYPE = 'website.log.settings';
  private static readonly WEB_FILTER_SETTINGS_EVENT_TYPE = 'web.filter.settings';
  private static readonly SAFE_LOG_RETENTION_DAYS = 30;
  private static readonly SAFE_DELETABLE_SYSTEM_EVENT_TYPES = [
    'admin.notify.sent',
    'backup.created',
    'backup.failed',
    'backup.restored',
    'pc.ram.clean.requested',
    'pc.ram.cleaned',
    'pc.registered',
    'pc.screenshot.requested',
    'pc.screenshot.captured',
    'pc.wake.sent',
    'session.preserved.offline_guest',
    'session.transferred',
  ] as const;
  private static readonly SAFE_DELETABLE_SYSTEM_EVENT_PREFIXES = ['command.'] as const;
  private static readonly DB_STORAGE_HISTORY_KEY = 'db.storage.history';
  private static readonly DB_STORAGE_HISTORY_MAX_DAYS = 180;
  private static readonly UUID_REGEX =
    /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

  constructor(private readonly prisma: PrismaService) {}

  async onModuleInit(): Promise<void> {
    const indexStatements = [
      `CREATE INDEX IF NOT EXISTS "idx_sessions_status_ended_at" ON "sessions"("status", "ended_at");`,
      `CREATE INDEX IF NOT EXISTS "idx_events_log_created_at" ON "events_log"("created_at");`,
      `CREATE INDEX IF NOT EXISTS "idx_events_log_type_created_at" ON "events_log"("event_type", "created_at");`,
      `CREATE INDEX IF NOT EXISTS "idx_events_log_pc_created_at" ON "events_log"("pc_id", "created_at");`,
    ];

    for (const sql of indexStatements) {
      try {
        await this.prisma.$executeRawUnsafe(sql);
      } catch {
        // Ignore startup index creation errors when DB is unavailable or read-only.
      }
    }
  }

  async getDailyRevenue(date?: string) {
    const summary = await this.getRevenueSummary('day', date);
    return {
      date: summary.anchorDate,
      closedSessions: summary.closedSessions,
      totalAmount: summary.totalAmount,
      serverTime: summary.serverTime,
    };
  }

  async getRevenueSummary(periodRaw?: string, date?: string) {
    const period = this.parsePeriod(periodRaw);
    const anchorDate = this.parseDate(date);
    const range = this.getRange(period, anchorDate);

    const [sessions, paidServiceRecords] = await Promise.all([
      this.computeEffectiveClosedSessions(range),
      this.getPaidServiceOrderRecords(range),
    ]);

    const sessionAmount = sessions.reduce((total, item) => {
      return total + item.effectiveAmount;
    }, 0);
    const serviceAmount = paidServiceRecords.reduce((total, item) => {
      return total + item.lineTotal;
    }, 0);
    const totalAmount = sessionAmount + serviceAmount;

    return {
      period,
      anchorDate: this.formatDate(anchorDate),
      periodLabel: this.buildPeriodLabel(period, range.start, range.endExclusive),
      rangeStart: range.start.toISOString(),
      rangeEndExclusive: range.endExclusive.toISOString(),
      closedSessions: sessions.length,
      serviceOrders: paidServiceRecords.length,
      sessionAmount,
      serviceAmount,
      totalAmount,
      serverTime: new Date().toISOString(),
    };
  }

  async getPcRevenueStats(periodRaw?: string, dateRaw?: string) {
    const period = this.parsePcRevenuePeriod(periodRaw);
    const anchorDate = this.parseDate(dateRaw);
    const range = this.getPcRevenueRange(period, anchorDate);

    const [paidServiceOrders, effectiveSessions, allPcs, powerConfig] = await Promise.all([
      this.getPaidServiceOrderRecords(range),
      this.computeEffectiveClosedSessions(range, true),
      this.prisma.pc.findMany({
        select: {
          id: true,
          name: true,
          groupId: true,
        },
      }),
      this.getPowerSettingsInternal(),
    ]);

    const sessionsByPcId = new Map<
      string,
      Array<{ durationSeconds: number | null; amount: number }>
    >();
    for (const s of effectiveSessions) {
      const list = sessionsByPcId.get(s.pcId) ?? [];
      list.push({
        durationSeconds: s.durationSeconds,
        amount: this.computeSessionPlayedAmount(s),
      });
      sessionsByPcId.set(s.pcId, list);
    }

    const pcs = allPcs.map((pc) => ({
      id: pc.id,
      name: pc.name,
      groupId: pc.groupId,
      sessions: sessionsByPcId.get(pc.id) ?? [],
    }));

    const items = this.buildPcRevenueStats(pcs, paidServiceOrders, powerConfig);
    const totalPlayHours = items.reduce((sum, item) => sum + item.playHours, 0);
    const totalPlaytimeRevenue = items.reduce((sum, item) => sum + item.playtimeRevenue, 0);
    const totalServiceRevenue = items.reduce((sum, item) => sum + item.serviceRevenue, 0);
    const totalRevenue = totalPlaytimeRevenue + totalServiceRevenue;
    const totalEstimatedKwh =
      Math.round(items.reduce((sum, item) => sum + item.estimatedKwh, 0) * 100) / 100;
    const totalElectricityCost = items.reduce(
      (sum, item) => sum + item.estimatedElectricityCost,
      0,
    );
    const totalNetRevenue = totalRevenue - totalElectricityCost;

    return {
      period,
      anchorDate: this.formatDate(anchorDate),
      periodLabel: this.buildPcRevenuePeriodLabel(period, range.start, range.endExclusive),
      rangeStart: range.start.toISOString(),
      rangeEndExclusive: range.endExclusive.toISOString(),
      totalPlayHours: Math.round(totalPlayHours * 10) / 10,
      totalPlaytimeRevenue,
      totalServiceRevenue,
      totalServiceOrders: paidServiceOrders.length,
      totalRevenue,
      electricityPricePerKwh: powerConfig.electricityPricePerKwh,
      defaultPlayWatts: powerConfig.defaultPlayWatts,
      totalEstimatedKwh,
      totalElectricityCost,
      totalNetRevenue,
      items,
      serverTime: new Date().toISOString(),
    };
  }

  async getSystemEvents(
    paramsOrLimit?:
      | string
      | {
          limit?: string;
          pcId?: string;
          agentId?: string;
          source?: string;
          search?: string;
        },
  ) {
    const params =
      typeof paramsOrLimit === 'string'
        ? { limit: paramsOrLimit }
        : (paramsOrLimit ?? {});

    const limit = this.parseLimit(params.limit);
    const where: Prisma.EventLogWhereInput = {
      eventType: {
        notIn: [
          ReportsService.WEBSITE_VISIT_EVENT_TYPE,
          ReportsService.WEBSITE_LOG_SETTINGS_EVENT_TYPE,
        ],
      },
    };

    const trimmedPcId = params.pcId?.trim();
    if (trimmedPcId) {
      if (!ReportsService.UUID_REGEX.test(trimmedPcId)) {
        return {
          items: [],
          total: 0,
          serverTime: new Date().toISOString(),
        };
      }
      where.pcId = trimmedPcId;
    }

    const trimmedAgentId = params.agentId?.trim();
    if (trimmedAgentId) {
      where.pc = {
        is: {
          agentId: {
            equals: trimmedAgentId,
            mode: 'insensitive',
          },
        },
      };
    }

    const trimmedSource = params.source?.trim().toUpperCase();
    if (
      trimmedSource &&
      trimmedSource !== 'ALL' &&
      (trimmedSource === EventSource.ADMIN ||
        trimmedSource === EventSource.SERVER ||
        trimmedSource === EventSource.CLIENT)
    ) {
      where.source = trimmedSource as EventSource;
    }

    const search = params.search?.trim().toLowerCase() ?? '';

    if (!search) {
      const [events, total] = await Promise.all([
        this.prisma.eventLog.findMany({
          where,
          orderBy: [{ createdAt: 'desc' }],
          take: limit,
          include: {
            pc: {
              select: {
                id: true,
                name: true,
                agentId: true,
              },
            },
          },
        }),
        this.prisma.eventLog.count({ where }),
      ]);

      return {
        items: events.map((item) => ({
          id: item.id,
          source: item.source,
          eventType: item.eventType,
          pcId: item.pcId,
          pcName: item.pc?.name ?? null,
          agentId: item.pc?.agentId ?? null,
          payload: this.sanitizeSystemEventPayload(item.eventType, item.payload),
          createdAt: item.createdAt.toISOString(),
        })),
        total,
        serverTime: new Date().toISOString(),
      };
    }

    const fetchTake = Math.max(limit * 5, 1000);
    const events = await this.prisma.eventLog.findMany({
      where,
      orderBy: [{ createdAt: 'desc' }],
      take: fetchTake,
      include: {
        pc: {
          select: {
            id: true,
            name: true,
            agentId: true,
          },
        },
      },
    });

    const matched = events
      .map((item) => {
        const sanitizedPayload = this.sanitizeSystemEventPayload(
          item.eventType,
          item.payload,
        );
        return {
          id: item.id,
          source: item.source,
          eventType: item.eventType,
          pcId: item.pcId,
          pcName: item.pc?.name ?? null,
          agentId: item.pc?.agentId ?? null,
          payload: sanitizedPayload,
          createdAt: item.createdAt.toISOString(),
        };
      })
      .filter((item) => {
        const payloadText =
          item.payload !== null && item.payload !== undefined
            ? JSON.stringify(item.payload).toLowerCase()
            : '';
        return (
          item.eventType.toLowerCase().includes(search) ||
          (item.pcName && item.pcName.toLowerCase().includes(search)) ||
          (item.agentId && item.agentId.toLowerCase().includes(search)) ||
          item.source.toLowerCase().includes(search) ||
          payloadText.includes(search)
        );
      });

    return {
      items: matched.slice(0, limit),
      total: matched.length,
      serverTime: new Date().toISOString(),
    };
  }

  private sanitizeSystemEventPayload(
    eventType: string,
    payload: Prisma.JsonValue | null,
  ): Prisma.JsonValue | null {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return payload;
    }

    const record = payload as Record<string, unknown>;

    if (eventType === 'pc.screenshot.captured' && 'imageBase64' in record) {
      const rest: Record<string, Prisma.JsonValue> = {};
      for (const [k, v] of Object.entries(record)) {
        if (k === 'imageBase64') continue;
        rest[k] = (v as Prisma.JsonValue) ?? null;
      }
      return rest;
    }

    if (
      eventType === ReportsService.WEB_FILTER_SETTINGS_EVENT_TYPE &&
      (Array.isArray(record.domains) || Array.isArray(record.blockedDomains))
    ) {
      const domainArray = Array.isArray(record.domains)
        ? record.domains
        : (record.blockedDomains as unknown[]);
      const rest: Record<string, Prisma.JsonValue> = {};
      for (const [k, v] of Object.entries(record)) {
        if (k === 'domains' || k === 'blockedDomains') continue;
        rest[k] = (v as Prisma.JsonValue) ?? null;
      }
      rest.domainCount = domainArray.length;
      return rest;
    }

    return payload;
  }

  async clearSystemEvents() {
    const result = await this.prisma.eventLog.deleteMany({
      where: this.buildSafeSystemLogDeleteWhere(),
    });

    return {
      deletedCount: result.count,
      serverTime: new Date().toISOString(),
    };
  }

  async getDatabaseStorage(daysRaw?: string) {
    const days = this.parseHistoryDays(daysRaw);
    const [databaseRows, tableRows] = await Promise.all([
      this.prisma.$queryRawUnsafe<
        Array<{
          db_name: string;
          size_bytes: bigint | number | string;
          size_pretty: string;
        }>
      >(`
        SELECT
          current_database() AS db_name,
          pg_database_size(current_database()) AS size_bytes,
          pg_size_pretty(pg_database_size(current_database())) AS size_pretty;
      `),
      this.prisma.$queryRawUnsafe<
        Array<{
          table_name: string;
          total_bytes: bigint | number | string;
          total_pretty: string;
          table_bytes: bigint | number | string;
          table_pretty: string;
          index_toast_bytes: bigint | number | string;
          index_toast_pretty: string;
        }>
      >(`
        SELECT
          relname AS table_name,
          pg_total_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass) AS total_bytes,
          pg_size_pretty(pg_total_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass)) AS total_pretty,
          pg_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass) AS table_bytes,
          pg_size_pretty(pg_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass)) AS table_pretty,
          pg_total_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass)
            - pg_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass) AS index_toast_bytes,
          pg_size_pretty(
            pg_total_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass)
            - pg_relation_size((quote_ident(schemaname)||'.'||quote_ident(relname))::regclass)
          ) AS index_toast_pretty
        FROM pg_stat_user_tables
        WHERE schemaname = 'public'
        ORDER BY total_bytes DESC
        LIMIT 12;
      `),
    ]);

    const databaseRow = databaseRows[0];
    const sizeBytes = this.numericToNumber(databaseRow?.size_bytes);
    const normalizedTables = tableRows.map((item) => {
      const totalBytes = this.numericToNumber(item.total_bytes);
      const tableBytes = this.numericToNumber(item.table_bytes);
      const indexToastBytes = this.numericToNumber(item.index_toast_bytes);
      return {
        tableName: item.table_name,
        totalBytes,
        totalPretty: item.total_pretty,
        tableBytes,
        tablePretty: item.table_pretty,
        indexToastBytes,
        indexToastPretty: item.index_toast_pretty,
      };
    });

    const history = await this.captureAndReadDbStorageHistory(sizeBytes, days);
    const dayDelta = this.buildDbStorageDayDelta(history);

    return {
      databaseName: databaseRow?.db_name ?? 'unknown',
      sizeBytes,
      sizePretty: databaseRow?.size_pretty ?? '0 bytes',
      dayDeltaBytes: dayDelta.deltaBytes,
      dayDeltaPercent: dayDelta.deltaPercent,
      topTables: normalizedTables,
      history,
      serverTime: new Date().toISOString(),
    };
  }

  @Cron(CronExpression.EVERY_DAY_AT_1AM)
  async snapshotDatabaseStorageDaily() {
    try {
      const rows = await this.prisma.$queryRawUnsafe<
        Array<{ size_bytes: bigint | number | string }>
      >(
        `SELECT pg_database_size(current_database()) AS size_bytes;`,
      );
      const sizeBytes = this.numericToNumber(rows[0]?.size_bytes);
      await this.captureAndReadDbStorageHistory(sizeBytes, ReportsService.DB_STORAGE_HISTORY_MAX_DAYS);
    } catch {
      // Ignore scheduler errors to avoid crashing the process.
    }
  }

  @Cron(CronExpression.EVERY_DAY_AT_2AM)
  async cleanupSafeSystemLogsDaily() {
    try {
      const cutoff = new Date(
        Date.now() - ReportsService.SAFE_LOG_RETENTION_DAYS * 24 * 60 * 60 * 1000,
      );
      await this.prisma.eventLog.deleteMany({
        where: {
          AND: [
            this.buildSafeSystemLogDeleteWhere(),
            {
              createdAt: {
                lt: cutoff,
              },
            },
          ],
        },
      });
    } catch {
      // Ignore scheduler errors to avoid crashing the process.
    }
  }

  private parsePeriod(rawPeriod?: string): RevenuePeriod {
    const value = rawPeriod?.trim().toLowerCase();
    if (value === 'week' || value === 'month' || value === 'year') {
      return value;
    }

    return 'day';
  }

  private parsePcRevenuePeriod(rawPeriod?: string): PcRevenuePeriod {
    const value = rawPeriod?.trim().toLowerCase();
    if (value === 'day' || value === 'week' || value === 'month' || value === 'year') {
      return value;
    }

    return 'week';
  }

  private parseHistoryDays(raw?: string): number {
    const parsed = Number(raw ?? '14');
    if (!Number.isFinite(parsed)) {
      return 14;
    }
    return Math.min(90, Math.max(7, Math.floor(parsed)));
  }

  private numericToNumber(value: bigint | number | string | null | undefined): number {
    if (typeof value === 'number') {
      return Number.isFinite(value) ? value : 0;
    }
    if (typeof value === 'bigint') {
      return Number(value);
    }
    if (typeof value === 'string') {
      const parsed = Number(value);
      return Number.isFinite(parsed) ? parsed : 0;
    }
    return 0;
  }

  private async captureAndReadDbStorageHistory(
    currentSizeBytes: number,
    takeDays: number,
  ): Promise<DbStorageHistoryPoint[]> {
    const today = this.formatDate(new Date());
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: ReportsService.DB_STORAGE_HISTORY_KEY },
    });

    const existing = this.parseDbStorageHistory(setting?.value);
    const normalized = existing
      .filter((item) => item.date && Number.isFinite(item.sizeBytes))
      .sort((a, b) => a.date.localeCompare(b.date));

    const todayIndex = normalized.findIndex((item) => item.date === today);
    let hasChanged = false;
    if (todayIndex >= 0) {
      if (normalized[todayIndex].sizeBytes !== currentSizeBytes) {
        normalized[todayIndex].sizeBytes = currentSizeBytes;
        hasChanged = true;
      }
    } else {
      normalized.push({ date: today, sizeBytes: currentSizeBytes });
      hasChanged = true;
    }

    while (normalized.length > ReportsService.DB_STORAGE_HISTORY_MAX_DAYS) {
      normalized.shift();
      hasChanged = true;
    }

    if (hasChanged) {
      await this.prisma.appSetting.upsert({
        where: { key: ReportsService.DB_STORAGE_HISTORY_KEY },
        create: {
          key: ReportsService.DB_STORAGE_HISTORY_KEY,
          value: JSON.stringify(normalized),
        },
        update: {
          value: JSON.stringify(normalized),
        },
      });
    }

    return normalized.slice(-takeDays);
  }

  private parseDbStorageHistory(rawValue?: string): DbStorageHistoryPoint[] {
    if (!rawValue) {
      return [];
    }

    try {
      const parsed = JSON.parse(rawValue) as Array<{ date?: unknown; sizeBytes?: unknown }>;
      if (!Array.isArray(parsed)) {
        return [];
      }

      return parsed
        .map((item) => {
          const date = typeof item.date === 'string' ? item.date.trim() : '';
          const sizeBytes = this.numericToNumber(
            typeof item.sizeBytes === 'string' ||
              typeof item.sizeBytes === 'number' ||
              typeof item.sizeBytes === 'bigint'
              ? (item.sizeBytes as string | number | bigint)
              : 0,
          );
          return { date, sizeBytes };
        })
        .filter((item) => !!item.date);
    } catch {
      return [];
    }
  }

  private buildDbStorageDayDelta(history: DbStorageHistoryPoint[]) {
    if (history.length < 2) {
      return {
        deltaBytes: 0,
        deltaPercent: 0,
      };
    }

    const latest = history[history.length - 1].sizeBytes;
    const previous = history[history.length - 2].sizeBytes;
    const deltaBytes = latest - previous;
    const deltaPercent =
      previous <= 0 ? 0 : Number((((latest - previous) / previous) * 100).toFixed(2));

    return {
      deltaBytes,
      deltaPercent,
    };
  }

  private parseDate(rawDate?: string): Date {
    const trimmed = rawDate?.trim();
    if (!trimmed) {
      return new Date();
    }

    const ymdMatch = /^(\d{4})-(\d{2})-(\d{2})$/.exec(trimmed);
    if (ymdMatch) {
      const y = Number(ymdMatch[1]);
      const m = Number(ymdMatch[2]);
      const d = Number(ymdMatch[3]);
      const localDate = new Date(y, m - 1, d, 0, 0, 0, 0);
      if (!Number.isNaN(localDate.getTime())) {
        return localDate;
      }
    }

    const parsed = new Date(trimmed);
    return Number.isNaN(parsed.getTime()) ? new Date() : parsed;
  }

  private getRange(period: RevenuePeriod, anchorDate: Date): TimeRange {
    const dayStart = new Date(
      anchorDate.getFullYear(),
      anchorDate.getMonth(),
      anchorDate.getDate(),
      0,
      0,
      0,
      0,
    );

    if (period === 'day') {
      const end = new Date(dayStart);
      end.setDate(end.getDate() + 1);
      return {
        start: dayStart,
        endExclusive: end,
      };
    }

    if (period === 'week') {
      const weekStart = new Date(dayStart);
      const dayOfWeek = weekStart.getDay();
      const offset = dayOfWeek === 0 ? -6 : 1 - dayOfWeek; // Monday start.
      weekStart.setDate(weekStart.getDate() + offset);
      const weekEnd = new Date(weekStart);
      weekEnd.setDate(weekEnd.getDate() + 7);
      return {
        start: weekStart,
        endExclusive: weekEnd,
      };
    }

    if (period === 'year') {
      const yearStart = new Date(dayStart.getFullYear(), 0, 1, 0, 0, 0, 0);
      const yearEnd = new Date(dayStart.getFullYear() + 1, 0, 1, 0, 0, 0, 0);
      return {
        start: yearStart,
        endExclusive: yearEnd,
      };
    }

    const monthStart = new Date(
      dayStart.getFullYear(),
      dayStart.getMonth(),
      1,
      0,
      0,
      0,
      0,
    );
    const monthEnd = new Date(
      monthStart.getFullYear(),
      monthStart.getMonth() + 1,
      1,
      0,
      0,
      0,
      0,
    );
    return {
      start: monthStart,
      endExclusive: monthEnd,
    };
  }

  private getPcRevenueRange(period: PcRevenuePeriod, anchorDate: Date): TimeRange {
    return this.getRange(period, anchorDate);
  }

  private formatDate(date: Date): string {
    const year = date.getFullYear();
    const month = `${date.getMonth() + 1}`.padStart(2, '0');
    const day = `${date.getDate()}`.padStart(2, '0');
    return `${year}-${month}-${day}`;
  }

  private buildPeriodLabel(
    period: RevenuePeriod,
    start: Date,
    endExclusive: Date,
  ): string {
    const toDisplayDate = (value: Date) => {
      const day = `${value.getDate()}`.padStart(2, '0');
      const month = `${value.getMonth() + 1}`.padStart(2, '0');
      const year = value.getFullYear();
      return `${day}-${month}-${year}`;
    };

    if (period === 'day') {
      return `Ngày ${toDisplayDate(start)}`;
    }

    if (period === 'week') {
      const end = new Date(endExclusive);
      end.setDate(end.getDate() - 1);
      return `Tuần ${toDisplayDate(start)} đến ${toDisplayDate(end)}`;
    }

    if (period === 'month') {
      const month = `${start.getMonth() + 1}`.padStart(2, '0');
      return `Tháng ${month}-${start.getFullYear()}`;
    }

    return `Năm ${start.getFullYear()}`;
  }

  private buildPcRevenuePeriodLabel(
    period: PcRevenuePeriod,
    start: Date,
    endExclusive: Date,
  ): string {
    const toDisplayDate = (value: Date) => {
      const day = `${value.getDate()}`.padStart(2, '0');
      const month = `${value.getMonth() + 1}`.padStart(2, '0');
      const year = value.getFullYear();
      return `${day}-${month}-${year}`;
    };

    if (period === 'day') {
      return `Ngày ${toDisplayDate(start)}`;
    }

    if (period === 'week') {
      const end = new Date(endExclusive);
      end.setDate(end.getDate() - 1);
      return `Tuần ${toDisplayDate(start)} đến ${toDisplayDate(end)}`;
    }

    if (period === 'month') {
      const month = `${start.getMonth() + 1}`.padStart(2, '0');
      return `Tháng ${month}-${start.getFullYear()}`;
    }

    return `Năm ${start.getFullYear()}`;
  }

  async getDashboardStats(periodRaw?: string) {
    const period = this.parseDashboardPeriod(periodRaw);
    const now = new Date();
    const currentRange = this.getCurrentDashboardRange(period, now);
    const previousRange = this.getPreviousComparableRange(currentRange);

    const [
      currentEffectiveSessions,
      previousEffectiveSessions,
      currentMemberNetCashByDay,
      previousMemberNetCashByDay,
      currentPaidServiceOrders,
      previousPaidServiceOrders,
      topMemberUsageRows,
      allPcs,
      totalMembers,
      vipMembers,
      currentPeriodMembers,
      previousPeriodMembers,
      currentPeriodVipMembers,
      previousPeriodVipMembers,
    ] = await Promise.all([
      this.computeEffectiveClosedSessions(currentRange, true),
      this.computeEffectiveClosedSessions(previousRange, true),
      this.getMemberNetCashByDay(currentRange),
      this.getMemberNetCashByDay(previousRange),
      this.getPaidServiceOrderRecords(currentRange),
      this.getPaidServiceOrderRecords(previousRange),
      this.getTopMemberUsageInRange(currentRange),
      this.prisma.pc.findMany({
        select: {
          id: true,
          name: true,
        },
      }),
      this.prisma.member.count(),
      this.prisma.member.count({ where: { memberType: 'VIP' } }),
      this.prisma.member.count({ where: { createdAt: { gte: currentRange.start, lt: currentRange.endExclusive } } }),
      this.prisma.member.count({ where: { createdAt: { gte: previousRange.start, lt: previousRange.endExclusive } } }),
      this.prisma.member.count({ where: { memberType: 'VIP', createdAt: { gte: currentRange.start, lt: currentRange.endExclusive } } }),
      this.prisma.member.count({ where: { memberType: 'VIP', createdAt: { gte: previousRange.start, lt: previousRange.endExclusive } } }),
    ]);

    const currentSessions = currentEffectiveSessions.map((s) => ({
      amount: s.effectiveAmount,
      playedAmount: this.computeSessionPlayedAmount(s),
      durationSeconds: s.durationSeconds,
      startedAt: s.startedAt,
      endedAt: s.endedAt,
    }));
    const previousSessions = previousEffectiveSessions.map((s) => ({
      amount: s.effectiveAmount,
      playedAmount: this.computeSessionPlayedAmount(s),
      durationSeconds: s.durationSeconds,
      startedAt: s.startedAt,
      endedAt: s.endedAt,
    }));

    const currentSessionsByPcId = new Map<
      string,
      Array<{ durationSeconds: number | null; amount: number }>
    >();
    for (const s of currentEffectiveSessions) {
      const list = currentSessionsByPcId.get(s.pcId) ?? [];
      list.push({
        durationSeconds: s.durationSeconds,
        amount: s.effectiveAmount,
      });
      currentSessionsByPcId.set(s.pcId, list);
    }
    const pcs = allPcs.map((pc) => ({
      id: pc.id,
      name: pc.name,
      sessions: currentSessionsByPcId.get(pc.id) ?? [],
    }));

    const sessionPlaytimeRevenue = currentSessions.reduce(
      (sum, session) => sum + Number(session.amount ?? 0),
      0,
    );
    const previousSessionPlaytimeRevenue = previousSessions.reduce(
      (sum, session) => sum + Number(session.amount ?? 0),
      0,
    );
    const playedRevenue = currentSessions.reduce(
      (sum, session) => sum + Number(session.playedAmount ?? 0),
      0,
    );
    const previousPlayedRevenue = previousSessions.reduce(
      (sum, session) => sum + Number(session.playedAmount ?? 0),
      0,
    );
    const topupRevenue = Array.from(currentMemberNetCashByDay.values()).reduce(
      (sum, entry) => sum + entry.netAmount,
      0,
    );
    const previousTopupRevenue = Array.from(previousMemberNetCashByDay.values()).reduce(
      (sum, entry) => sum + entry.netAmount,
      0,
    );
    const playtimeRevenue = sessionPlaytimeRevenue + topupRevenue;
    const previousPlaytimeRevenue =
      previousSessionPlaytimeRevenue + previousTopupRevenue;
    const serviceRevenue = currentPaidServiceOrders.reduce(
      (sum, record) => sum + record.lineTotal,
      0,
    );
    const previousServiceRevenue = previousPaidServiceOrders.reduce(
      (sum, record) => sum + record.lineTotal,
      0,
    );
    const totalRevenue = playtimeRevenue + serviceRevenue;
    const previousTotalRevenue = previousPlaytimeRevenue + previousServiceRevenue;

    const totalPlaySeconds = currentSessions.reduce(
      (sum, session) => sum + Math.max(0, session.durationSeconds ?? 0),
      0,
    );
    const previousPlaySeconds = previousSessions.reduce(
      (sum, session) => sum + Math.max(0, session.durationSeconds ?? 0),
      0,
    );
    const totalPlayHours = Math.round(totalPlaySeconds / 3600);

    const maxTopMemberConsumedSeconds = Math.max(
      1,
      topMemberUsageRows[0]?.consumedSeconds ?? 0,
    );

    const topMembers = topMemberUsageRows.map((member, index) => {
      const playHours = Math.round(member.consumedSeconds / 3600);
      return {
        username: member.username,
        rank: `${index + 1}`,
        playHours,
        progress:
          member.consumedSeconds <= 0
            ? 0
            : Math.max(
                0,
                Math.min(
                  100,
                  Math.round((member.consumedSeconds / maxTopMemberConsumedSeconds) * 100),
                ),
              ),
      };
    });

    const pcPlaytimes = pcs.map((pc) => {
      const seconds = pc.sessions.reduce(
        (sum, session) => sum + Math.max(0, session.durationSeconds ?? 0),
        0,
      );
      return {
        name: pc.name,
        playHours: Math.round(seconds / 3600),
      };
    });

    const sortedMost = [...pcPlaytimes].sort((a, b) => b.playHours - a.playHours);
    const sortedLeast = [...pcPlaytimes].sort((a, b) => a.playHours - b.playHours);
    const maxHours = Math.max(1, sortedMost[0]?.playHours ?? 0);

    const topPcs = sortedMost.slice(0, 5).map((item) => ({
      name: item.name,
      playHours: item.playHours,
      progress: item.playHours <= 0 ? 0 : Math.round((item.playHours / maxHours) * 100),
    }));

    const leastPcs = sortedLeast.slice(0, 5).map((item) => ({
      name: item.name,
      playHours: item.playHours,
      progress: item.playHours <= 0 ? 0 : Math.round((item.playHours / maxHours) * 100),
    }));

    const topServiceItems = this.buildTopServiceItems(currentPaidServiceOrders);
    const pcRevenueStats = this.buildPcRevenueStats(pcs, currentPaidServiceOrders);

    return {
      period,
      topupRevenue,
      playedRevenue,
      playtimeRevenue,
      serviceRevenue,
      totalRevenue,
      totalPlayHours,
      topupGrowth: this.formatGrowth(topupRevenue, previousTopupRevenue),
      playedGrowth: this.formatGrowth(playedRevenue, previousPlayedRevenue),
      playtimeGrowth: this.formatGrowth(playtimeRevenue, previousPlaytimeRevenue),
      serviceGrowth: this.formatGrowth(serviceRevenue, previousServiceRevenue),
      totalGrowth: this.formatGrowth(totalRevenue, previousTotalRevenue),
      playhoursGrowth: this.formatGrowth(totalPlaySeconds, previousPlaySeconds),
      dailyData: this.buildRevenueChartData(
        period,
        currentSessions,
        currentPaidServiceOrders,
        currentMemberNetCashByDay,
      ),
      topMembers,
      topPcs,
      leastPcs,
      topServiceItems,
      pcRevenueStats,
      weeklyDistribution: this.buildWeeklyDistribution(currentSessions),
      hourlyDistribution: this.buildHourlyDistribution(currentSessions),
      totalMembers,
      vipMembers,
      totalMembersGrowth: this.formatGrowth(currentPeriodMembers, previousPeriodMembers),
      vipMembersGrowth: this.formatGrowth(currentPeriodVipMembers, previousPeriodVipMembers),
      serverTime: new Date().toISOString(),
    };
  }

  private parseDashboardPeriod(rawPeriod?: string): DashboardPeriod {
    const normalized = rawPeriod?.trim().toLowerCase();
    if (normalized === 'day' || normalized === 'month' || normalized === 'year') {
      return normalized;
    }
    return 'week';
  }

  private getCurrentDashboardRange(period: DashboardPeriod, now: Date): TimeRange {
    if (period === 'day') {
      return {
        start: new Date(now.getFullYear(), now.getMonth(), now.getDate(), 0, 0, 0, 0),
        endExclusive: now,
      };
    }

    if (period === 'year') {
      return {
        start: new Date(now.getFullYear(), 0, 1, 0, 0, 0, 0),
        endExclusive: now,
      };
    }

    if (period === 'month') {
      return {
        start: new Date(now.getFullYear(), now.getMonth(), 1, 0, 0, 0, 0),
        endExclusive: now,
      };
    }

    const dayOfWeek = now.getDay();
    const offset = dayOfWeek === 0 ? -6 : 1 - dayOfWeek;
    return {
      start: new Date(now.getFullYear(), now.getMonth(), now.getDate() + offset, 0, 0, 0, 0),
      endExclusive: now,
    };
  }

  private getPreviousComparableRange(current: TimeRange): TimeRange {
    const durationMs = Math.max(
      1,
      current.endExclusive.getTime() - current.start.getTime(),
    );
    const previousEnd = current.start;
    const previousStart = new Date(previousEnd.getTime() - durationMs);
    return {
      start: previousStart,
      endExclusive: previousEnd,
    };
  }

  private formatGrowth(current: number, previous: number): string {
    if (!Number.isFinite(current) || current <= 0) {
      return '0.0%';
    }

    if (!Number.isFinite(previous) || previous <= 0) {
      return '▲ +100.0%';
    }

    const percent = ((current - previous) / previous) * 100;
    const abs = Math.abs(percent).toFixed(1);
    return percent >= 0 ? `▲ +${abs}%` : `▼ -${abs}%`;
  }

  private computeSessionPlayedAmount(session: EffectiveClosedSession): number {
    if (session.ownerKind === 'ADMIN') {
      return 0;
    }
    if (session.rawAmount > 0) {
      return session.rawAmount;
    }
    if (
      session.ownerKind === 'MEMBER' &&
      session.pricePerMinute > 0 &&
      (session.durationSeconds ?? 0) > 0
    ) {
      return Math.round(((session.durationSeconds ?? 0) / 60) * session.pricePerMinute);
    }
    return 0;
  }

  private buildRevenueChartData(
    period: DashboardPeriod,
    sessions: Array<{
      amount: unknown;
      playedAmount?: number;
      durationSeconds: number | null;
      endedAt: Date | null;
      startedAt: Date;
    }>,
    paidServiceOrders: PaidServiceOrderRecord[],
    memberNetCashByDay: Map<string, { count: number; netAmount: number }>,
  ) {
    if (period === 'day') {
      let topupRevenue = 0;
      let playedRevenue = 0;
      let playtimeRevenue = 0;
      let serviceRevenue = 0;
      let totalSeconds = 0;

      for (const session of sessions) {
        playtimeRevenue += Number(session.amount ?? 0);
        playedRevenue += Number(session.playedAmount ?? session.amount ?? 0);
        totalSeconds += Math.max(0, session.durationSeconds ?? 0);
      }

      for (const entry of memberNetCashByDay.values()) {
        topupRevenue += entry.netAmount;
        playtimeRevenue += entry.netAmount;
      }

      for (const order of paidServiceOrders) {
        serviceRevenue += order.lineTotal;
      }

      return [
        {
          label: 'Hôm nay',
          topupRevenue,
          playedRevenue,
          playtimeRevenue,
          serviceRevenue,
          playHours: Math.round((totalSeconds / 3600) * 10) / 10,
        },
      ];
    }

    if (period === 'year') {
      const labels = [
        'T1', 'T2', 'T3', 'T4', 'T5', 'T6',
        'T7', 'T8', 'T9', 'T10', 'T11', 'T12',
      ];
      const buckets = labels.map((label) => ({
        label,
        topupRevenue: 0,
        playedRevenue: 0,
        playtimeRevenue: 0,
        serviceRevenue: 0,
        playHours: 0,
      }));

      for (const session of sessions) {
        const at = session.endedAt ?? session.startedAt;
        const monthIndex = at.getMonth();
        if (monthIndex >= 0 && monthIndex < 12) {
          buckets[monthIndex].playtimeRevenue += Number(session.amount ?? 0);
          buckets[monthIndex].playedRevenue += Number(session.playedAmount ?? session.amount ?? 0);
          buckets[monthIndex].playHours += Math.max(0, session.durationSeconds ?? 0) / 3600;
        }
      }

      for (const [dayKey, entry] of memberNetCashByDay) {
        const date = this.parseDate(dayKey);
        const monthIndex = date.getMonth();
        if (monthIndex >= 0 && monthIndex < 12) {
          buckets[monthIndex].topupRevenue += entry.netAmount;
          buckets[monthIndex].playtimeRevenue += entry.netAmount;
        }
      }

      for (const order of paidServiceOrders) {
        const monthIndex = order.paidAt.getMonth();
        if (monthIndex >= 0 && monthIndex < 12) {
          buckets[monthIndex].serviceRevenue += order.lineTotal;
        }
      }

      return buckets.map((bucket) => ({
        ...bucket,
        playHours: Math.round(bucket.playHours * 10) / 10,
      }));
    }

    if (period === 'month') {
      const bucketCount = 5;
      const buckets = Array.from({ length: bucketCount }, (_, index) => ({
        label: `Tuan ${index + 1}`,
        topupRevenue: 0,
        playedRevenue: 0,
        playtimeRevenue: 0,
        serviceRevenue: 0,
        playHours: 0,
      }));

      for (const session of sessions) {
        const at = session.endedAt ?? session.startedAt;
        const weekIndex = Math.min(
          bucketCount - 1,
          Math.max(0, Math.floor((at.getDate() - 1) / 7)),
        );
        buckets[weekIndex].playtimeRevenue += Number(session.amount ?? 0);
        buckets[weekIndex].playedRevenue += Number(session.playedAmount ?? session.amount ?? 0);
        buckets[weekIndex].playHours += Math.max(0, session.durationSeconds ?? 0) / 3600;
      }

      for (const [dayKey, entry] of memberNetCashByDay) {
        const date = this.parseDate(dayKey);
        const weekIndex = Math.min(
          bucketCount - 1,
          Math.max(0, Math.floor((date.getDate() - 1) / 7)),
        );
        buckets[weekIndex].topupRevenue += entry.netAmount;
        buckets[weekIndex].playtimeRevenue += entry.netAmount;
      }

      for (const order of paidServiceOrders) {
        const weekIndex = Math.min(
          bucketCount - 1,
          Math.max(0, Math.floor((order.paidAt.getDate() - 1) / 7)),
        );
        buckets[weekIndex].serviceRevenue += order.lineTotal;
      }

      return buckets.map((bucket) => ({
        ...bucket,
        playHours: Math.round(bucket.playHours * 10) / 10,
      }));
    }

    const labels = ['T2', 'T3', 'T4', 'T5', 'T6', 'T7', 'CN'];
    const buckets = labels.map((label) => ({
      label,
      topupRevenue: 0,
      playedRevenue: 0,
      playtimeRevenue: 0,
      serviceRevenue: 0,
      playHours: 0,
    }));

    for (const session of sessions) {
      const at = session.endedAt ?? session.startedAt;
      const dayIndex = (at.getDay() + 6) % 7;
      buckets[dayIndex].playtimeRevenue += Number(session.amount ?? 0);
      buckets[dayIndex].playedRevenue += Number(session.playedAmount ?? session.amount ?? 0);
      buckets[dayIndex].playHours += Math.max(0, session.durationSeconds ?? 0) / 3600;
    }

    for (const [dayKey, entry] of memberNetCashByDay) {
      const date = this.parseDate(dayKey);
      const dayIndex = (date.getDay() + 6) % 7;
      buckets[dayIndex].topupRevenue += entry.netAmount;
      buckets[dayIndex].playtimeRevenue += entry.netAmount;
    }

    for (const order of paidServiceOrders) {
      const dayIndex = (order.paidAt.getDay() + 6) % 7;
      buckets[dayIndex].serviceRevenue += order.lineTotal;
    }

    return buckets.map((bucket) => ({
      ...bucket,
      playHours: Math.round(bucket.playHours * 10) / 10,
    }));
  }

  private buildWeeklyDistribution(
    sessions: Array<{
      durationSeconds: number | null;
      endedAt: Date | null;
      startedAt: Date;
    }>,
  ) {
    const labels = ['T2', 'T3', 'T4', 'T5', 'T6', 'T7', 'CN'];
    const secondsByDay = Array.from({ length: 7 }, () => 0);

    for (const session of sessions) {
      const at = session.endedAt ?? session.startedAt;
      const dayIndex = (at.getDay() + 6) % 7;
      secondsByDay[dayIndex] += Math.max(0, session.durationSeconds ?? 0);
    }

    return labels.map((label, dayIndex) => ({
      label,
      playHours: Math.round((secondsByDay[dayIndex] / 3600) * 10) / 10,
      isWeekend: dayIndex >= 5,
    }));
  }

  private buildHourlyDistribution(
    sessions: Array<{
      durationSeconds: number | null;
      startedAt: Date;
    }>,
  ) {
    const buckets = [
      { label: 'Sáng (8h-12h)', seconds: 0 },
      { label: 'Trưa (12h-14h)', seconds: 0 },
      { label: 'Chiều (14h-18h)', seconds: 0 },
      { label: 'Tối (18h-22h)', seconds: 0 },
      { label: 'Đêm (22h-8h)', seconds: 0 },
    ];

    for (const session of sessions) {
      const hour = session.startedAt.getHours();
      const seconds = Math.max(0, session.durationSeconds ?? 0);
      if (hour >= 8 && hour < 12) {
        buckets[0].seconds += seconds;
      } else if (hour >= 12 && hour < 14) {
        buckets[1].seconds += seconds;
      } else if (hour >= 14 && hour < 18) {
        buckets[2].seconds += seconds;
      } else if (hour >= 18 && hour < 22) {
        buckets[3].seconds += seconds;
      } else {
        buckets[4].seconds += seconds;
      }
    }

    return buckets.map((item) => ({
      label: item.label,
      playHours: Math.round((item.seconds / 3600) * 10) / 10,
    }));
  }

  private buildTopServiceItems(paidServiceOrders: PaidServiceOrderRecord[]) {
    const aggregates = new Map<
      string,
      {
        name: string;
        category: string | null;
        quantity: number;
        revenue: number;
        orderCount: number;
      }
    >();

    for (const order of paidServiceOrders) {
      const existing = aggregates.get(order.serviceItemId);
      if (!existing) {
        aggregates.set(order.serviceItemId, {
          name: order.serviceItemName,
          category: order.serviceItemCategory,
          quantity: Math.max(0, order.quantity),
          revenue: order.lineTotal,
          orderCount: 1,
        });
        continue;
      }

      existing.quantity += Math.max(0, order.quantity);
      existing.revenue += order.lineTotal;
      existing.orderCount += 1;
    }

    return Array.from(aggregates.values())
      .sort((a, b) => {
        if (b.quantity !== a.quantity) {
          return b.quantity - a.quantity;
        }
        return b.revenue - a.revenue;
      })
      .slice(0, 10)
      .map((item) => ({
        name: item.name,
        category: item.category,
        quantity: item.quantity,
        revenue: item.revenue,
        orderCount: item.orderCount,
      }));
  }

  private async getTopMemberUsageInRange(range: TimeRange) {
    return [];
  }

  private async getPaidServiceOrderRecords(range: TimeRange): Promise<PaidServiceOrderRecord[]> {
    const paidEvents = await this.prisma.eventLog.findMany({
      where: {
        eventType: 'service.order.paid',
        createdAt: {
          gte: range.start,
          lt: range.endExclusive,
        },
      },
      select: {
        createdAt: true,
        payload: true,
      },
      orderBy: [{ createdAt: 'asc' }],
    });

    const orderPaidAtMap = new Map<string, Date>();
    for (const event of paidEvents) {
      const orderIds = this.extractOrderIdsFromPayload(event.payload);
      for (const orderId of orderIds) {
        if (!orderPaidAtMap.has(orderId)) {
          orderPaidAtMap.set(orderId, event.createdAt);
        }
      }
    }

    if (orderPaidAtMap.size > 0) {
      const orderIds = Array.from(orderPaidAtMap.keys());
      const paidOrders = await this.prisma.pcServiceOrder.findMany({
        where: {
          id: {
            in: orderIds,
          },
        },
        select: {
          id: true,
          pcId: true,
          serviceItemId: true,
          quantity: true,
          lineTotal: true,
          pc: {
            select: {
              name: true,
            },
          },
          serviceItem: {
            select: {
              name: true,
              category: true,
            },
          },
        },
      });

      return paidOrders
        .map((order) => {
          const paidAt = orderPaidAtMap.get(order.id);
          if (!paidAt) {
            return null;
          }

          return {
            orderId: order.id,
            paidAt,
            pcId: order.pcId,
            pcName: order.pc?.name ?? null,
            serviceItemId: order.serviceItemId,
            serviceItemName: order.serviceItem.name,
            serviceItemCategory: order.serviceItem.category,
            quantity: Math.max(0, order.quantity),
            lineTotal: Number(order.lineTotal ?? 0),
          };
        })
        .filter(
          (item): item is PaidServiceOrderRecord =>
            !!item && item.quantity > 0 && item.lineTotal > 0,
        );
    }

    return [];
  }

  private async getPowerSettingsInternal() {
    const [priceSetting, wattsSetting, groupWattsSetting, groups] = await Promise.all([
      this.prisma.appSetting.findUnique({ where: { key: 'POWER_PRICE_PER_KWH' } }),
      this.prisma.appSetting.findUnique({ where: { key: 'POWER_DEFAULT_PLAY_WATTS' } }),
      this.prisma.appSetting.findUnique({ where: { key: 'POWER_GROUP_WATTS_JSON' } }),
      this.prisma.pcGroup.findMany({
        select: { id: true, name: true },
        orderBy: [{ isDefault: 'desc' }, { name: 'asc' }],
      }),
    ]);

    const parsedPrice = Number(priceSetting?.value ?? 3000);
    const electricityPricePerKwh =
      Number.isFinite(parsedPrice) && parsedPrice >= 0 ? Math.round(parsedPrice) : 3000;

    const parsedWatts = Number(wattsSetting?.value ?? 250);
    const defaultPlayWatts =
      Number.isFinite(parsedWatts) && parsedWatts > 0 ? Math.round(parsedWatts) : 250;

    const groupWattsMap = new Map<string, number>();
    if (groupWattsSetting?.value) {
      try {
        const parsed = JSON.parse(groupWattsSetting.value) as Record<string, unknown>;
        for (const [k, v] of Object.entries(parsed)) {
          const w = Number(v);
          if (Number.isFinite(w) && w > 0) {
            groupWattsMap.set(k, Math.round(w));
          }
        }
      } catch {
        // Ignore invalid JSON
      }
    }

    return {
      electricityPricePerKwh,
      defaultPlayWatts,
      groupWattsMap,
      groups,
    };
  }

  async getPowerSettings() {
    const config = await this.getPowerSettingsInternal();
    return {
      electricityPricePerKwh: config.electricityPricePerKwh,
      defaultPlayWatts: config.defaultPlayWatts,
      groups: config.groups.map((g) => ({
        groupId: g.id,
        groupName: g.name,
        playWatts: config.groupWattsMap.get(g.id) ?? config.defaultPlayWatts,
      })),
    };
  }

  async savePowerSettings(body: {
    electricityPricePerKwh?: number;
    defaultPlayWatts?: number;
    groupWatts?: Array<{ groupId: string; playWatts: number }>;
  }) {
    const price =
      body.electricityPricePerKwh !== undefined &&
      Number.isFinite(Number(body.electricityPricePerKwh)) &&
      Number(body.electricityPricePerKwh) >= 0
        ? Math.round(Number(body.electricityPricePerKwh))
        : 3000;
    const defaultWatts =
      body.defaultPlayWatts !== undefined &&
      Number.isFinite(Number(body.defaultPlayWatts)) &&
      Number(body.defaultPlayWatts) > 0
        ? Math.round(Number(body.defaultPlayWatts))
        : 250;

    const groupMap: Record<string, number> = {};
    if (Array.isArray(body.groupWatts)) {
      for (const item of body.groupWatts) {
        const w = Number(item?.playWatts);
        if (item?.groupId && Number.isFinite(w) && w > 0) {
          groupMap[item.groupId] = Math.round(w);
        }
      }
    }

    await Promise.all([
      this.prisma.appSetting.upsert({
        where: { key: 'POWER_PRICE_PER_KWH' },
        update: { value: String(price) },
        create: { key: 'POWER_PRICE_PER_KWH', value: String(price) },
      }),
      this.prisma.appSetting.upsert({
        where: { key: 'POWER_DEFAULT_PLAY_WATTS' },
        update: { value: String(defaultWatts) },
        create: { key: 'POWER_DEFAULT_PLAY_WATTS', value: String(defaultWatts) },
      }),
      this.prisma.appSetting.upsert({
        where: { key: 'POWER_GROUP_WATTS_JSON' },
        update: { value: JSON.stringify(groupMap) },
        create: { key: 'POWER_GROUP_WATTS_JSON', value: JSON.stringify(groupMap) },
      }),
    ]);

    return this.getPowerSettings();
  }

  private buildPcRevenueStats(
    pcs: Array<{
      id: string;
      name: string;
      groupId?: string | null;
      sessions: Array<{
        durationSeconds: number | null;
        amount: unknown;
      }>;
    }>,
    paidServiceOrders: PaidServiceOrderRecord[],
    powerConfig?: {
      electricityPricePerKwh: number;
      defaultPlayWatts: number;
      groupWattsMap: Map<string, number>;
    },
  ) {
    const serviceRevenueByPcId = new Map<string, number>();
    for (const order of paidServiceOrders) {
      if (!order.pcId) {
        continue;
      }
      const current = serviceRevenueByPcId.get(order.pcId) ?? 0;
      serviceRevenueByPcId.set(order.pcId, current + Math.max(0, order.lineTotal));
    }

    const pricePerKwh = powerConfig?.electricityPricePerKwh ?? 3000;
    const defaultWatts = powerConfig?.defaultPlayWatts ?? 250;

    const stats = pcs.map((pc) => {
      const totalSeconds = pc.sessions.reduce(
        (sum, session) => sum + Math.max(0, session.durationSeconds ?? 0),
        0,
      );
      const exactHours = totalSeconds / 3600;
      const playHours = Math.round(exactHours * 10) / 10;
      const playtimeRevenue = pc.sessions.reduce(
        (sum, session) => sum + Math.max(0, Number(session.amount ?? 0)),
        0,
      );
      const serviceRevenue = serviceRevenueByPcId.get(pc.id) ?? 0;
      const totalRevenue = playtimeRevenue + serviceRevenue;

      const playWatts =
        (pc.groupId && powerConfig?.groupWattsMap.get(pc.groupId)) || defaultWatts;
      const estimatedKwh = Math.round(((exactHours * playWatts) / 1000) * 100) / 100;
      const estimatedElectricityCost = Math.round(estimatedKwh * pricePerKwh);
      const netRevenueAfterElectricity = totalRevenue - estimatedElectricityCost;

      return {
        pcId: pc.id,
        pcName: pc.name,
        playHours,
        playtimeRevenue,
        serviceRevenue,
        totalRevenue,
        playWatts,
        estimatedKwh,
        estimatedElectricityCost,
        netRevenueAfterElectricity,
      };
    });

    const maxTotalRevenue = Math.max(
      1,
      ...stats.map((item) => Math.max(0, item.totalRevenue)),
    );
    const maxPlayHours = Math.max(1, ...stats.map((item) => Math.max(0, item.playHours)));

    return stats
      .sort((a, b) => {
        if (b.totalRevenue !== a.totalRevenue) {
          return b.totalRevenue - a.totalRevenue;
        }
        if (b.playHours !== a.playHours) {
          return b.playHours - a.playHours;
        }
        return a.pcName.localeCompare(b.pcName);
      })
      .map((item) => ({
        ...item,
        revenueProgress:
          item.totalRevenue <= 0 ? 0 : Math.round((item.totalRevenue / maxTotalRevenue) * 100),
        playHoursProgress:
          item.playHours <= 0 ? 0 : Math.round((item.playHours / maxPlayHours) * 100),
      }));
  }

  private extractOrderIdsFromPayload(payload: unknown): string[] {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return [];
    }

    const record = payload as Record<string, unknown>;
    const rawOrderIds = record.orderIds;
    if (!Array.isArray(rawOrderIds)) {
      return [];
    }

    const normalized = rawOrderIds
      .map((value) => (typeof value === 'string' ? value.trim() : ''))
      .filter((value) => !!value);

    return Array.from(new Set(normalized));
  }

  private buildSafeSystemLogDeleteWhere() {
    const safeTypeConditions = [
      ...ReportsService.SAFE_DELETABLE_SYSTEM_EVENT_TYPES.map((eventType) => ({
        eventType,
      })),
      ...ReportsService.SAFE_DELETABLE_SYSTEM_EVENT_PREFIXES.map((prefix) => ({
        eventType: {
          startsWith: prefix,
        },
      })),
    ];

    return {
      AND: [
        {
          eventType: {
            notIn: [
              ReportsService.WEBSITE_VISIT_EVENT_TYPE,
              ReportsService.WEBSITE_LOG_SETTINGS_EVENT_TYPE,
              ReportsService.WEB_FILTER_SETTINGS_EVENT_TYPE,
            ],
          },
        },
        {
          OR: safeTypeConditions,
        },
      ],
    };
  }

  private parseLimit(rawLimit?: string): number {
    const parsed = Number(rawLimit ?? '200');
    if (!Number.isFinite(parsed)) {
      return 200;
    }

    return Math.min(1000, Math.max(20, Math.floor(parsed)));
  }

  async getPcAnalytics(periodRaw?: string) {
    const period = this.parsePcRevenuePeriod(periodRaw);
    const now = new Date();
    const range = this.getPcRevenueRange(period, now);
    
    // Total seconds in this period
    const totalPeriodSeconds = Math.max(1, (range.endExclusive.getTime() - range.start.getTime()) / 1000);

    const pcs = await this.prisma.pc.findMany({
      select: {
        id: true,
        name: true,
        sessions: {
          where: {
            status: 'CLOSED',
            endedAt: { gte: range.start, lt: range.endExclusive },
          },
          select: {
            durationSeconds: true,
          },
        },
      },
    });

    const items = pcs.map((pc) => {
      const sessionCount = pc.sessions.length;
      const totalDurationSeconds = pc.sessions.reduce(
        (sum, session) => sum + Math.max(0, session.durationSeconds ?? 0),
        0
      );
      
      const utilizationPercentage = Math.min(100, (totalDurationSeconds / totalPeriodSeconds) * 100);

      return {
        pcId: pc.id,
        pcName: pc.name,
        totalDurationSeconds,
        playHours: Math.round(totalDurationSeconds / 3600 * 10) / 10,
        utilizationPercentage: Math.round(utilizationPercentage * 100) / 100, // round to 2 decimals
        sessionCount,
      };
    });

    return {
      period,
      rangeStart: range.start.toISOString(),
      rangeEndExclusive: range.endExclusive.toISOString(),
      items: items.sort((a, b) => b.utilizationPercentage - a.utilizationPercentage),
      serverTime: new Date().toISOString(),
    };
  }

  async getTaxReport(params: {
    type?: string;
    year?: number;
    month?: number;
    quarter?: number;
    startDate?: string;
    endDate?: string;
    ratio?: number;
    vatRate?: number;
    pitRate?: number;
    serviceVatRate?: number;
    servicePitRate?: number;
  }) {
    const type = (params.type || 'month').toLowerCase();
    const now = new Date();
    const year = params.year && params.year >= 2000 ? params.year : now.getFullYear();
    const month = params.month && params.month >= 1 && params.month <= 12 ? params.month : now.getMonth() + 1;
    const quarter = params.quarter && params.quarter >= 1 && params.quarter <= 4 ? params.quarter : Math.floor(now.getMonth() / 3) + 1;
    const ratio = Math.max(1, Math.min(100, typeof params.ratio === 'number' && !isNaN(params.ratio) ? params.ratio : 100));
    const vatRate = typeof params.vatRate === 'number' && !isNaN(params.vatRate) ? Math.max(0, params.vatRate) : 5;
    const pitRate = typeof params.pitRate === 'number' && !isNaN(params.pitRate) ? Math.max(0, params.pitRate) : 2;
    const serviceVatRate =
      typeof params.serviceVatRate === 'number' && !isNaN(params.serviceVatRate)
        ? Math.max(0, params.serviceVatRate)
        : 3;
    const servicePitRate =
      typeof params.servicePitRate === 'number' && !isNaN(params.servicePitRate)
        ? Math.max(0, params.servicePitRate)
        : 1.5;

    const formatDisplayVn = (d: Date) => {
      const dd = `${d.getDate()}`.padStart(2, '0');
      const mm = `${d.getMonth() + 1}`.padStart(2, '0');
      return `${dd}/${mm}/${d.getFullYear()}`;
    };

    let start: Date;
    let endExclusive: Date;
    let periodLabel: string;

    if (type === 'quarter') {
      start = new Date(year, (quarter - 1) * 3, 1, 0, 0, 0, 0);
      endExclusive = new Date(year, quarter * 3, 1, 0, 0, 0, 0);
      periodLabel = `Quý ${quarter}/${year}`;
    } else if (type === 'year') {
      start = new Date(year, 0, 1, 0, 0, 0, 0);
      endExclusive = new Date(year + 1, 0, 1, 0, 0, 0, 0);
      periodLabel = `Năm ${year}`;
    } else if (type === 'custom' && params.startDate && params.endDate) {
      let parsedStart = this.parseDate(params.startDate);
      let parsedEnd = this.parseDate(params.endDate);
      if (parsedStart > parsedEnd) {
        const tmp = parsedStart;
        parsedStart = parsedEnd;
        parsedEnd = tmp;
      }
      start = new Date(
        parsedStart.getFullYear(),
        parsedStart.getMonth(),
        parsedStart.getDate(),
        0,
        0,
        0,
        0,
      );
      endExclusive = new Date(
        parsedEnd.getFullYear(),
        parsedEnd.getMonth(),
        parsedEnd.getDate() + 1,
        0,
        0,
        0,
        0,
      );
      periodLabel = `${formatDisplayVn(start)} đến ${formatDisplayVn(parsedEnd)}`;
    } else {
      // month default
      start = new Date(year, month - 1, 1, 0, 0, 0, 0);
      endExclusive = new Date(year, month, 1, 0, 0, 0, 0);
      periodLabel = `Tháng ${String(month).padStart(2, '0')}/${year}`;
    }

    const range = { start, endExclusive };

    const [sessions, paidServiceRecords, memberCashByDay] = await Promise.all([
      this.computeEffectiveClosedSessions(range),
      this.getPaidServiceOrderRecords(range),
      this.getMemberNetCashByDay(range),
    ]);

    const sessionsByDay = new Map<string, { count: number; amount: number }>();
    for (const session of sessions) {
      if (!session.endedAt) continue;
      const dayKey = this.formatDate(session.endedAt);
      const curr = sessionsByDay.get(dayKey) || { count: 0, amount: 0 };
      if (session.effectiveAmount > 0) {
        curr.count += 1;
      }
      curr.amount += session.effectiveAmount;
      sessionsByDay.set(dayKey, curr);
    }

    const servicesByDay = new Map<string, number>();
    for (const record of paidServiceRecords) {
      if (!record.paidAt) continue;
      const dayKey = this.formatDate(record.paidAt);
      const curr = servicesByDay.get(dayKey) || 0;
      servicesByDay.set(dayKey, curr + Number(record.lineTotal ?? 0));
    }

    const dayOfWeekNames = ['Chủ nhật', 'Thứ Hai', 'Thứ Ba', 'Thứ Tư', 'Thứ Năm', 'Thứ Sáu', 'Thứ Bảy'];
    const dailyBreakdown = [];
    const iter = new Date(start);

    let totalActualGuestPlaytime = 0;
    let totalActualMemberTopup = 0;
    let totalActualPlaytime = 0;
    let totalActualService = 0;
    let totalTaxablePlaytime = 0;
    let totalTaxableService = 0;
    let totalVatAmount = 0;
    let totalPitAmount = 0;

    while (iter < endExclusive) {
      const dayKey = this.formatDate(iter);
      const dayOfWeek = dayOfWeekNames[iter.getDay()];
      const sData = sessionsByDay.get(dayKey) || { count: 0, amount: 0 };
      const mData = memberCashByDay.get(dayKey) || { count: 0, netAmount: 0 };
      const srvAmount = Math.round(servicesByDay.get(dayKey) || 0);

      const guestPlaytime = Math.round(sData.amount);
      const memberTopup = Math.round(mData.netAmount);
      const combinedPlaytime = Math.max(0, guestPlaytime + memberTopup);
      const actualTotal = combinedPlaytime + srvAmount;

      const taxablePlaytime = Math.round(combinedPlaytime * (ratio / 100));
      const taxableService = Math.round(srvAmount * (ratio / 100));
      const taxableTotal = taxablePlaytime + taxableService;

      const vatAmount = Math.round(
        taxablePlaytime * (vatRate / 100) + taxableService * (serviceVatRate / 100),
      );
      const pitAmount = Math.round(
        taxablePlaytime * (pitRate / 100) + taxableService * (servicePitRate / 100),
      );
      const totalTax = vatAmount + pitAmount;

      totalActualGuestPlaytime += guestPlaytime;
      totalActualMemberTopup += memberTopup;
      totalActualPlaytime += combinedPlaytime;
      totalActualService += srvAmount;
      totalTaxablePlaytime += taxablePlaytime;
      totalTaxableService += taxableService;
      totalVatAmount += vatAmount;
      totalPitAmount += pitAmount;

      dailyBreakdown.push({
        date: dayKey,
        dayOfWeek,
        sessionCount: sData.count + mData.count,
        actualGuestPlaytime: guestPlaytime,
        actualMemberTopup: memberTopup,
        actualPlaytime: combinedPlaytime,
        actualService: srvAmount,
        actualTotal,
        taxablePlaytime,
        taxableService,
        taxableTotal,
        vatAmount,
        pitAmount,
        totalTax,
      });

      iter.setDate(iter.getDate() + 1);
    }

    const totalActualRevenue = totalActualPlaytime + totalActualService;
    const totalTaxableRevenue = totalTaxablePlaytime + totalTaxableService;
    const totalTaxAmount = totalVatAmount + totalPitAmount;

    const inclusiveEnd = new Date(endExclusive.getTime() - 24 * 60 * 60 * 1000);
    const safeInclusiveEnd = inclusiveEnd < start ? start : inclusiveEnd;

    return {
      periodType: type,
      periodLabel,
      startDate: start.toISOString(),
      endDate: endExclusive.toISOString(),
      startDateDisplay: formatDisplayVn(start),
      endDateDisplay: formatDisplayVn(safeInclusiveEnd),
      taxRatio: ratio,
      vatRate,
      pitRate,
      serviceVatRate,
      servicePitRate,
      totalActualGuestPlaytime,
      totalActualMemberTopup,
      totalActualPlaytime,
      totalActualService,
      totalActualRevenue,
      totalTaxablePlaytime,
      totalTaxableService,
      totalTaxableRevenue,
      totalVatAmount,
      totalPitAmount,
      totalTaxAmount,
      dailyBreakdown,
      serverTime: new Date().toISOString(),
    };
  }

  private async getMemberNetCashByDay(
    range: TimeRange,
  ): Promise<Map<string, { count: number; netAmount: number }>> {
    const requestLookbackStart = new Date(
      range.start.getTime() - 7 * 24 * 60 * 60 * 1000,
    );

    const [directEvents, requestEvents] = await Promise.all([
      this.prisma.eventLog.findMany({
        where: {
          eventType: {
            in: ['member.topup', 'member.balance.adjusted'],
          },
          createdAt: {
            gte: range.start,
            lt: range.endExclusive,
          },
        },
        select: {
          eventType: true,
          payload: true,
          createdAt: true,
        },
      }),
      this.prisma.eventLog.findMany({
        where: {
          eventType: {
            in: ['member.topup.requested', 'member.withdraw.requested'],
          },
          createdAt: {
            gte: requestLookbackStart,
            lt: range.endExclusive,
          },
        },
        select: {
          eventType: true,
          payload: true,
          createdAt: true,
        },
      }),
    ]);

    const byDay = new Map<string, { count: number; netAmount: number }>();

    for (const ev of directEvents) {
      const p = this.asRecord(ev.payload) ?? {};
      const dayKey = this.formatDate(ev.createdAt);

      if (ev.eventType === 'member.topup') {
        const faceAmount = Math.max(0, Number(p.amount ?? 0));
        if (faceAmount <= 0) continue;
        const curr = byDay.get(dayKey) || { count: 0, netAmount: 0 };
        curr.count += 1;
        curr.netAmount += faceAmount;
        byDay.set(dayKey, curr);
      } else if (ev.eventType === 'member.balance.adjusted') {
        const delta = Math.round(Number(p.amountDelta ?? 0) * 100) / 100;
        if (delta === 0) continue;
        const rawNote = typeof p.note === 'string' ? p.note : '';
        const isGift =
          p.isGift === true ||
          (delta > 0 && /tặng|tang tien|khuyến mãi|khuyen mai/i.test(rawNote));
        if (isGift) continue;

        const curr = byDay.get(dayKey) || { count: 0, netAmount: 0 };
        if (delta > 0) {
          curr.count += 1;
        }
        curr.netAmount += delta;
        byDay.set(dayKey, curr);
      }
    }

    for (const ev of requestEvents) {
      const p = this.asRecord(ev.payload) ?? {};
      const status = typeof p.status === 'string' ? p.status.toUpperCase() : 'PENDING';
      if (status !== 'APPROVED') continue;

      const effectiveTimeStr =
        (typeof p.approvedAt === 'string' && p.approvedAt) ||
        (typeof p.requestedAt === 'string' && p.requestedAt) ||
        ev.createdAt.toISOString();
      const effectiveDate = new Date(effectiveTimeStr);
      const safeDate = Number.isNaN(effectiveDate.getTime())
        ? ev.createdAt
        : effectiveDate;

      if (safeDate < range.start || safeDate >= range.endExclusive) {
        continue;
      }

      const faceAmount = Math.max(
        0,
        Number(p.processedAmount ?? p.amount ?? 0),
      );
      if (faceAmount <= 0) continue;

      const dayKey = this.formatDate(safeDate);
      const curr = byDay.get(dayKey) || { count: 0, netAmount: 0 };
      if (ev.eventType === 'member.topup.requested') {
        curr.count += 1;
        curr.netAmount += faceAmount;
      } else if (ev.eventType === 'member.withdraw.requested') {
        curr.netAmount -= faceAmount;
      }
      byDay.set(dayKey, curr);
    }

    return byDay;
  }

  private async computeEffectiveClosedSessions(
    range: TimeRange,
    clipToRange = false,
  ): Promise<EffectiveClosedSession[]> {
    const sessions = await this.prisma.session.findMany({
      where: clipToRange
        ? {
            status: 'CLOSED',
            startedAt: { lt: range.endExclusive },
            endedAt: { gt: range.start },
          }
        : {
            status: 'CLOSED',
            endedAt: {
              gte: range.start,
              lt: range.endExclusive,
            },
          },
      include: {
        pc: {
          select: {
            id: true,
            name: true,
            agentId: true,
          },
        },
      },
      orderBy: [{ endedAt: 'desc' }],
    });

    if (sessions.length === 0) {
      return [];
    }

    let minStartedAtMs = sessions[0].startedAt.getTime();
    const pcIdSet = new Set<string>();
    for (const s of sessions) {
      pcIdSet.add(s.pcId);
      const ms = s.startedAt.getTime();
      if (ms < minStartedAtMs) {
        minStartedAtMs = ms;
      }
    }

    const lookbackStart = new Date(minStartedAtMs - 7 * 24 * 60 * 60 * 1000);
    const lookaheadEnd = new Date(range.endExclusive.getTime() + 60 * 1000);

    const presenceEvents = await this.prisma.eventLog.findMany({
      where: {
        pcId: { in: Array.from(pcIdSet) },
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
        createdAt: {
          gte: lookbackStart,
          lte: lookaheadEnd,
        },
      },
      select: {
        pcId: true,
        eventType: true,
        payload: true,
        createdAt: true,
      },
      orderBy: [{ createdAt: 'asc' }],
    });

    const eventsByPcId = new Map<
      string,
      Array<{
        eventType: string;
        payload: Prisma.JsonValue | null;
        createdAt: Date;
      }>
    >();
    const memberIds = new Set<string>();

    for (const ev of presenceEvents) {
      if (!ev.pcId) continue;
      const list = eventsByPcId.get(ev.pcId) ?? [];
      list.push(ev);
      eventsByPcId.set(ev.pcId, list);

      if (ev.eventType === 'member.pc.presence') {
        const obj = this.asRecord(ev.payload);
        const mId = typeof obj?.memberId === 'string' ? obj.memberId.trim() : '';
        if (mId && ReportsService.UUID_REGEX.test(mId)) {
          memberIds.add(mId);
        }
      }
    }

    const memberMap = new Map<
      string,
      { id: string; username: string; fullName: string; memberType: string }
    >();
    if (memberIds.size > 0) {
      const members = await this.prisma.member.findMany({
        where: { id: { in: Array.from(memberIds) } },
        select: {
          id: true,
          username: true,
          fullName: true,
          memberType: true,
        },
      });
      for (const m of members) {
        memberMap.set(m.id, m);
      }
    }

    return sessions.map((session) => {
      let rawAmount = Math.max(0, Number(session.amount ?? 0));
      const pcEvents = eventsByPcId.get(session.pcId) ?? [];
      const startWindowMs = session.startedAt.getTime() - 60_000;
      const endWindowMs = (session.endedAt ?? session.startedAt).getTime() + 5_000;

      let matchedPresence: {
        eventType: string;
        payload: Record<string, unknown>;
      } | null = null;

      // 1. Check active presence events created within [startedAt - 60s, endedAt + 5s]
      for (const ev of pcEvents) {
        const evMs = ev.createdAt.getTime();
        if (evMs > endWindowMs) {
          break;
        }
        if (evMs >= startWindowMs) {
          const obj = this.asRecord(ev.payload);
          if (obj && obj.isActive === true) {
            matchedPresence = { eventType: ev.eventType, payload: obj };
          }
        }
      }

      // 2. Fallback: check if a user was already active right before startWindowMs (e.g. resumed session)
      if (!matchedPresence) {
        let lastBeforeStart: {
          eventType: string;
          payload: Record<string, unknown>;
        } | null = null;
        for (const ev of pcEvents) {
          if (ev.createdAt.getTime() >= startWindowMs) {
            break;
          }
          const obj = this.asRecord(ev.payload);
          if (obj) {
            lastBeforeStart = { eventType: ev.eventType, payload: obj };
          }
        }
        if (lastBeforeStart && lastBeforeStart.payload.isActive === true) {
          matchedPresence = lastBeforeStart;
        }
      }

      let ownerKind: 'GUEST' | 'VIP' | 'MEMBER' | 'ADMIN' = 'GUEST';
      let memberUsername: string | null = null;
      let guestPrepaidAmount = 0;

      if (matchedPresence?.eventType === 'admin.pc.presence') {
        ownerKind = 'ADMIN';
      } else if (matchedPresence?.eventType === 'member.pc.presence') {
        const mId =
          typeof matchedPresence.payload.memberId === 'string'
            ? matchedPresence.payload.memberId.trim()
            : '';
        const memberRecord = mId ? memberMap.get(mId) : undefined;
        memberUsername =
          memberRecord?.username ??
          (typeof matchedPresence.payload.username === 'string'
            ? matchedPresence.payload.username.trim()
            : null);
        const isVip = memberRecord
          ? memberRecord.memberType === 'VIP'
          : matchedPresence.payload.memberType === 'VIP';
        ownerKind = isVip ? 'VIP' : 'MEMBER';
      } else if (matchedPresence?.eventType === 'guest.pc.presence') {
        ownerKind = 'GUEST';
        guestPrepaidAmount = Math.max(
          0,
          Number(matchedPresence.payload.prepaidAmount ?? 0),
        );
      }

      const rawSessionAmount = rawAmount;
      let effectiveStartedAt = session.startedAt;
      let effectiveEndedAt = session.endedAt;
      let effectiveDurationSeconds = session.durationSeconds;
      let effectiveBillableMinutes = session.billableMinutes;

      if (clipToRange && session.endedAt) {
        const sessionStartMs = session.startedAt.getTime();
        const sessionEndMs = session.endedAt.getTime();
        const isFullyInside =
          sessionStartMs >= range.start.getTime() &&
          sessionEndMs <= range.endExclusive.getTime();

        if (!isFullyInside) {
          const fullWallSeconds = Math.max(
            0,
            Math.floor((sessionEndMs - sessionStartMs) / 1000),
          );
          const clippedStartMs = Math.max(sessionStartMs, range.start.getTime());
          const clippedEndMs = Math.min(sessionEndMs, range.endExclusive.getTime());
          const clippedWallSeconds = Math.max(
            0,
            Math.floor((clippedEndMs - clippedStartMs) / 1000),
          );
          const ratio =
            fullWallSeconds > 0
              ? Math.min(1, clippedWallSeconds / fullWallSeconds)
              : 0;

          effectiveStartedAt = new Date(clippedStartMs);
          effectiveEndedAt = new Date(clippedEndMs);
          effectiveDurationSeconds = Math.round(
            Math.max(0, session.durationSeconds ?? fullWallSeconds) * ratio,
          );
          effectiveBillableMinutes = Math.ceil(effectiveDurationSeconds / 60);
          rawAmount = Math.round(rawSessionAmount * ratio);
        }
      }

      const effectiveAmount =
        ownerKind === 'ADMIN' || ownerKind === 'MEMBER' ? 0 : rawAmount;

      return {
        id: session.id,
        pcId: session.pcId,
        pcName: session.pc?.name ?? 'Máy trạm',
        agentId: session.pc?.agentId ?? '-',
        startedAt: effectiveStartedAt,
        endedAt: effectiveEndedAt,
        durationSeconds: effectiveDurationSeconds,
        billableMinutes: effectiveBillableMinutes,
        pricePerMinute: Math.max(0, Number(session.pricePerMinute ?? 0)),
        rawAmount,
        effectiveAmount,
        closedReason: session.closedReason,
        ownerKind,
        memberUsername,
        guestPrepaidAmount,
      };
    });
  }

  async getTransactionsReport(params: {
    period?: string;
    date?: string;
    includeZeroSessions?: string;
    type?: string;
    search?: string;
  }) {
    const period = this.parsePeriod(params.period);
    const anchorDate = this.parseDate(params.date);
    const range = this.getRange(period, anchorDate);
    const requestLookbackStart = new Date(
      range.start.getTime() - 7 * 24 * 60 * 60 * 1000,
    );

    const [effectiveSessions, directEvents, requestEvents] = await Promise.all([
      this.computeEffectiveClosedSessions(range),
      this.prisma.eventLog.findMany({
        where: {
          eventType: {
            in: [
              'member.topup',
              'member.balance.adjusted',
              'member.gift.playtime',
              'member.balance.transferred',
              'service.order.paid',
              'guest.prepaid.converted',
              'guest.prepaid.deducted',
            ],
          },
          createdAt: {
            gte: range.start,
            lt: range.endExclusive,
          },
        },
        include: {
          pc: {
            select: {
              id: true,
              name: true,
              agentId: true,
            },
          },
        },
        orderBy: [{ createdAt: 'desc' }],
      }),
      this.prisma.eventLog.findMany({
        where: {
          eventType: {
            in: ['member.topup.requested', 'member.withdraw.requested'],
          },
          createdAt: {
            gte: requestLookbackStart,
            lt: range.endExclusive,
          },
        },
        include: {
          pc: {
            select: {
              id: true,
              name: true,
              agentId: true,
            },
          },
        },
        orderBy: [{ createdAt: 'desc' }],
      }),
    ]);

    // Batch-fetch service orders referenced in service.order.paid events for clean item summaries
    const serviceOrderIdSet = new Set<string>();
    for (const ev of directEvents) {
      if (ev.eventType === 'service.order.paid') {
        for (const id of this.extractOrderIdsFromPayload(ev.payload)) {
          if (ReportsService.UUID_REGEX.test(id)) {
            serviceOrderIdSet.add(id);
          }
        }
      }
    }

    const serviceOrderMap = new Map<
      string,
      { name: string; quantity: number; lineTotal: number }
    >();
    if (serviceOrderIdSet.size > 0) {
      const orders = await this.prisma.pcServiceOrder.findMany({
        where: { id: { in: Array.from(serviceOrderIdSet) } },
        select: {
          id: true,
          quantity: true,
          lineTotal: true,
          serviceItem: {
            select: { name: true },
          },
        },
      });
      for (const order of orders) {
        serviceOrderMap.set(order.id, {
          name: order.serviceItem?.name ?? 'Món',
          quantity: Math.max(1, order.quantity),
          lineTotal: Number(order.lineTotal ?? 0),
        });
      }
    }

    const allItems: TransactionReportItem[] = [];

    // 1. Map closed sessions
    for (const s of effectiveSessions) {
      let typeLabel = 'Giờ chơi khách';
      let pcName = s.pcName;
      if (s.ownerKind === 'VIP') {
        typeLabel = 'Giờ chơi VIP';
        pcName = s.memberUsername
          ? `${s.pcName} (VIP ${s.memberUsername})`
          : `${s.pcName} (VIP)`;
      } else if (s.ownerKind === 'MEMBER') {
        typeLabel = 'Phiên hội viên';
        pcName = s.memberUsername
          ? `${s.pcName} (Hội viên ${s.memberUsername})`
          : s.pcName;
      } else if (s.ownerKind === 'ADMIN') {
        typeLabel = 'Phiên hội viên';
        pcName = `${s.pcName} (Admin)`;
      } else if (s.guestPrepaidAmount > 0) {
        typeLabel = 'Khách trả trước';
      }

      const computedDurationSeconds =
        s.durationSeconds ??
        (s.endedAt
          ? Math.max(
              0,
              Math.floor((s.endedAt.getTime() - s.startedAt.getTime()) / 1000),
            )
          : 0);
      const billableMinutes =
        s.billableMinutes !== null && s.billableMinutes !== undefined
          ? s.billableMinutes
          : Math.max(0, Math.ceil(computedDurationSeconds / 60));

      const statusLabel =
        s.effectiveAmount > 0
          ? 'Đã thu tiền'
          : s.closedReason === 'AUTO_OFFLINE'
            ? 'Đóng tự động'
            : 'Đã kết thúc';

      allItems.push({
        id: s.id,
        transactionType: 'SESSION',
        typeLabel,
        pcName,
        agentId: s.agentId,
        startedAt: s.startedAt.toISOString(),
        endedAt: s.endedAt ? s.endedAt.toISOString() : null,
        billableMinutes,
        amount: s.effectiveAmount,
        displayAmount: s.effectiveAmount,
        isNegative: false,
        isNonRevenue: s.effectiveAmount === 0,
        statusLabel,
        reasonLabel: this.translateClosedReason(s.closedReason),
        createdAt: (s.endedAt ?? s.startedAt).toISOString(),
      });
    }

    // 2. Map direct financial events
    for (const ev of directEvents) {
      const p = this.asRecord(ev.payload) ?? {};
      const evCreatedIso = ev.createdAt.toISOString();

      if (ev.eventType === 'member.topup') {
        const faceAmount = Math.max(0, Number(p.amount ?? 0));
        const username = typeof p.username === 'string' ? p.username.trim() : '';
        const comboName = typeof p.comboName === 'string' ? p.comboName.trim() : '';
        const rawNote = typeof p.note === 'string' ? p.note : '';
        const isCombo =
          p.isComboPurchase === true || rawNote.startsWith('Bán thẻ Combo');

        const pcName = isCombo
          ? username
            ? `Combo ${username}`
            : comboName
              ? `Combo ${comboName}`
              : 'Thẻ Combo'
          : ev.pc?.name
            ? `${ev.pc.name} (Hội viên ${username || '?'})`
            : username
              ? `Hội viên ${username}`
              : 'Hội viên';

        allItems.push({
          id: ev.id,
          transactionType: 'TOPUP',
          typeLabel: isCombo ? 'Bán gói Combo' : 'Nạp hội viên',
          pcName,
          agentId: ev.pc?.agentId ?? '-',
          startedAt: null,
          endedAt: null,
          billableMinutes: null,
          amount: faceAmount,
          displayAmount: faceAmount,
          isNegative: false,
          isNonRevenue: faceAmount === 0,
          statusLabel: 'Đã thu tiền',
          reasonLabel: this.cleanVietnameseReason(
            rawNote,
            typeof p.createdBy === 'string' ? p.createdBy : undefined,
            isCombo ? 'Bán gói Combo' : 'Nạp tiền tại quầy',
          ),
          createdAt: evCreatedIso,
        });
      } else if (ev.eventType === 'member.gift.playtime') {
        const faceAmount = Math.max(0, Number(p.amount ?? 0));
        const username = typeof p.username === 'string' ? p.username.trim() : '';
        allItems.push({
          id: ev.id,
          transactionType: 'GIFT',
          typeLabel: 'Tặng khuyến mãi',
          pcName: username ? `Hội viên ${username}` : 'Hội viên',
          agentId: ev.pc?.agentId ?? '-',
          startedAt: null,
          endedAt: null,
          billableMinutes: null,
          amount: 0,
          displayAmount: faceAmount,
          isNegative: false,
          isNonRevenue: true,
          statusLabel: 'Hoàn tất',
          reasonLabel: this.cleanVietnameseReason(
            typeof p.note === 'string' ? p.note : undefined,
            typeof p.createdBy === 'string' ? p.createdBy : undefined,
            'Tặng giờ chơi khuyến mãi',
          ),
          createdAt: evCreatedIso,
        });
      } else if (ev.eventType === 'member.balance.adjusted') {
        const delta = Math.round(Number(p.amountDelta ?? 0) * 100) / 100;
        const username = typeof p.username === 'string' ? p.username.trim() : '';
        const rawNote = typeof p.note === 'string' ? p.note : '';
        const isGift =
          p.isGift === true ||
          (delta > 0 && /tặng|tang tien|khuyến mãi|khuyen mai/i.test(rawNote));

        if (isGift) {
          allItems.push({
            id: ev.id,
            transactionType: 'GIFT',
            typeLabel: 'Tặng khuyến mãi',
            pcName: username ? `Hội viên ${username}` : 'Hội viên',
            agentId: ev.pc?.agentId ?? '-',
            startedAt: null,
            endedAt: null,
            billableMinutes: null,
            amount: 0,
            displayAmount: Math.abs(delta),
            isNegative: false,
            isNonRevenue: true,
            statusLabel: 'Hoàn tất',
            reasonLabel: this.cleanVietnameseReason(
              rawNote,
              typeof p.createdBy === 'string' ? p.createdBy : undefined,
              'Tặng khuyến mãi',
            ),
            createdAt: evCreatedIso,
          });
        } else {
          allItems.push({
            id: ev.id,
            transactionType: 'ADJUST',
            typeLabel: 'Điều chỉnh số dư',
            pcName: username ? `Hội viên ${username}` : 'Hội viên',
            agentId: ev.pc?.agentId ?? '-',
            startedAt: null,
            endedAt: null,
            billableMinutes: null,
            amount: delta,
            displayAmount: delta,
            isNegative: delta < 0,
            isNonRevenue: delta === 0,
            statusLabel: delta > 0 ? 'Đã thu tiền' : 'Hoàn tất',
            reasonLabel: this.cleanVietnameseReason(
              rawNote,
              typeof p.createdBy === 'string' ? p.createdBy : undefined,
              'Điều chỉnh số dư',
            ),
            createdAt: evCreatedIso,
          });
        }
      } else if (ev.eventType === 'member.balance.transferred') {
        const faceAmount = Math.max(0, Number(p.amount ?? 0));
        const srcUser =
          typeof p.sourceUsername === 'string' ? p.sourceUsername.trim() : '?';
        const dstUser =
          typeof p.targetUsername === 'string' ? p.targetUsername.trim() : '?';
        const agentId =
          (typeof p.agentId === 'string' && p.agentId.trim()) ||
          ev.pc?.agentId ||
          '-';
        allItems.push({
          id: ev.id,
          transactionType: 'TRANSFER',
          typeLabel: 'Chuyển tiền',
          pcName: `${srcUser} ➔ ${dstUser}`,
          agentId,
          startedAt: null,
          endedAt: null,
          billableMinutes: null,
          amount: 0,
          displayAmount: faceAmount,
          isNegative: false,
          isNonRevenue: true,
          statusLabel: 'Hoàn tất',
          reasonLabel: this.cleanVietnameseReason(
            typeof p.note === 'string' ? p.note : undefined,
            typeof p.createdBy === 'string' ? p.createdBy : undefined,
            `Chuyển từ ${srcUser} sang ${dstUser}`,
          ),
          createdAt: evCreatedIso,
        });
      } else if (ev.eventType === 'service.order.paid') {
        const orderIds = this.extractOrderIdsFromPayload(ev.payload);
        const aggregatedByItem = new Map<string, number>();
        let fallbackTotal = 0;
        for (const oid of orderIds) {
          const orderInfo = serviceOrderMap.get(oid);
          if (orderInfo) {
            aggregatedByItem.set(
              orderInfo.name,
              (aggregatedByItem.get(orderInfo.name) ?? 0) + orderInfo.quantity,
            );
            fallbackTotal += orderInfo.lineTotal;
          }
        }
        const paidAmount = Math.max(
          0,
          Number(p.paidAmount ?? fallbackTotal ?? 0),
        );
        const itemSummary = Array.from(aggregatedByItem.entries())
          .map(([name, qty]) => `${name} x${qty}`)
          .join(', ');
        const rawNote = typeof p.note === 'string' ? p.note.trim() : '';
        const isAutoPaid = rawNote === 'Auto-paid on session close';
        const customNote =
          rawNote && !isAutoPaid
            ? this.cleanVietnameseReason(rawNote, undefined, '')
            : '';

        let reasonLabel = itemSummary;
        if (reasonLabel && customNote) {
          reasonLabel = `${reasonLabel} — ${customNote}`;
        } else if (!reasonLabel) {
          reasonLabel =
            customNote ||
            (isAutoPaid
              ? 'Tự động thu khi chốt phiên'
              : `Thanh toán ${Number(p.paidOrderCount || orderIds.length || 1)} món dịch vụ`);
        }

        allItems.push({
          id: ev.id,
          transactionType: 'SERVICE',
          typeLabel: 'Dịch vụ',
          pcName: ev.pc?.name ?? 'Tại quầy',
          agentId: ev.pc?.agentId ?? '-',
          startedAt: null,
          endedAt: null,
          billableMinutes: null,
          amount: paidAmount,
          displayAmount: paidAmount,
          isNegative: false,
          isNonRevenue: paidAmount === 0,
          statusLabel: 'Đã thu tiền',
          reasonLabel,
          createdAt: evCreatedIso,
        });
      } else if (
        ev.eventType === 'guest.prepaid.converted' ||
        ev.eventType === 'guest.prepaid.deducted'
      ) {
        const rawVal = Number(p.amount ?? 0);
        const signedVal =
          ev.eventType === 'guest.prepaid.deducted'
            ? -Math.abs(rawVal)
            : Math.abs(rawVal);
        const totalPrepaid = Number(p.totalPrepaid ?? 0);
        const pcLabel =
          ev.pc?.name ||
          (typeof p.pcName === 'string' && p.pcName.trim()) ||
          'Khách trả trước';
        allItems.push({
          id: ev.id,
          transactionType: 'ADJUST',
          typeLabel: 'Khách trả trước',
          pcName: pcLabel,
          agentId: ev.pc?.agentId ?? '-',
          startedAt: null,
          endedAt: null,
          billableMinutes: null,
          amount: 0,
          displayAmount: signedVal,
          isNegative: signedVal < 0,
          isNonRevenue: true,
          statusLabel: 'Hoàn tất',
          reasonLabel:
            signedVal >= 0
              ? `Nạp thêm trả trước (Tổng: ${totalPrepaid.toLocaleString('vi-VN')}đ)`
              : `Trừ tiền trả trước (Còn: ${totalPrepaid.toLocaleString('vi-VN')}đ)`,
          createdAt: evCreatedIso,
        });
      }
    }

    // 3. Map client topup & withdraw request events (using effective timestamp in range)
    for (const ev of requestEvents) {
      const p = this.asRecord(ev.payload) ?? {};
      const status = typeof p.status === 'string' ? p.status.toUpperCase() : 'PENDING';
      const effectiveTimeStr =
        (status === 'APPROVED' && typeof p.approvedAt === 'string' && p.approvedAt) ||
        (status === 'REJECTED' && typeof p.rejectedAt === 'string' && p.rejectedAt) ||
        (typeof p.requestedAt === 'string' && p.requestedAt) ||
        ev.createdAt.toISOString();
      const effectiveDate = new Date(effectiveTimeStr);
      const safeDate = Number.isNaN(effectiveDate.getTime())
        ? ev.createdAt
        : effectiveDate;

      if (safeDate < range.start || safeDate >= range.endExclusive) {
        continue;
      }

      const faceAmount = Math.max(
        0,
        Number(p.processedAmount ?? p.amount ?? 0),
      );
      const username = typeof p.username === 'string' ? p.username.trim() : '';
      const pcLabel =
        (typeof p.pcName === 'string' && p.pcName.trim()) ||
        ev.pc?.name ||
        null;
      const pcName = pcLabel
        ? `${pcLabel} (Hội viên ${username || '?'})`
        : username
          ? `Hội viên ${username}`
          : 'Hội viên';
      const agentId =
        (typeof p.agentId === 'string' && p.agentId.trim()) ||
        ev.pc?.agentId ||
        '-';
      const isApproved = status === 'APPROVED';
      const isRejected = status === 'REJECTED';
      const rejectNote =
        typeof p.rejectNote === 'string' ? p.rejectNote.trim() : '';

      if (ev.eventType === 'member.topup.requested') {
        allItems.push({
          id: ev.id,
          transactionType: 'TOPUP',
          typeLabel: 'Nạp tại máy',
          pcName,
          agentId,
          startedAt: null,
          endedAt: null,
          billableMinutes: null,
          amount: isApproved ? faceAmount : 0,
          displayAmount: faceAmount,
          isNegative: false,
          isNonRevenue: !isApproved,
          statusLabel: isApproved
            ? 'Đã thu tiền'
            : isRejected
              ? 'Từ chối'
              : 'Chờ duyệt',
          reasonLabel: isRejected
            ? rejectNote
              ? `Từ chối: ${rejectNote}`
              : 'Từ chối yêu cầu nạp tại máy'
            : this.cleanVietnameseReason(
                typeof p.note === 'string' ? p.note : undefined,
                typeof p.approvedBy === 'string' ? p.approvedBy : undefined,
                'Nạp tiền từ máy trạm',
              ),
          createdAt: safeDate.toISOString(),
        });
      } else if (ev.eventType === 'member.withdraw.requested') {
        allItems.push({
          id: ev.id,
          transactionType: 'WITHDRAW',
          typeLabel: 'Rút tiền',
          pcName,
          agentId,
          startedAt: null,
          endedAt: null,
          billableMinutes: null,
          amount: isApproved ? -faceAmount : 0,
          displayAmount: -faceAmount,
          isNegative: true,
          isNonRevenue: !isApproved,
          statusLabel: isApproved
            ? 'Hoàn tất'
            : isRejected
              ? 'Từ chối'
              : 'Chờ duyệt',
          reasonLabel: isRejected
            ? rejectNote
              ? `Từ chối: ${rejectNote}`
              : 'Từ chối yêu cầu rút tiền'
            : this.cleanVietnameseReason(
                typeof p.note === 'string' ? p.note : undefined,
                typeof p.approvedBy === 'string' ? p.approvedBy : undefined,
                'Hoàn tiền / Rút tiền hội viên',
              ),
          createdAt: safeDate.toISOString(),
        });
      }
    }

    // Sort all items descending by createdAt
    allItems.sort(
      (a, b) => new Date(b.createdAt).getTime() - new Date(a.createdAt).getTime(),
    );

    // Compute period summary totals BEFORE optional UI filters
    let totalTopupAmount = 0;
    let totalSessionAmount = 0;
    let totalServiceAmount = 0;
    let hiddenZeroSessionCount = 0;

    for (const item of allItems) {
      if (item.transactionType === 'SESSION') {
        totalSessionAmount += item.amount;
        if (item.amount === 0) {
          hiddenZeroSessionCount += 1;
        }
      } else if (item.transactionType === 'SERVICE') {
        totalServiceAmount += item.amount;
      } else if (
        item.transactionType === 'TOPUP' ||
        item.transactionType === 'WITHDRAW' ||
        item.transactionType === 'ADJUST'
      ) {
        totalTopupAmount += item.amount;
      }
    }

    totalTopupAmount = Math.round(totalTopupAmount * 100) / 100;
    totalSessionAmount = Math.round(totalSessionAmount * 100) / 100;
    totalServiceAmount = Math.round(totalServiceAmount * 100) / 100;
    const totalGrand =
      Math.round(
        (totalTopupAmount + totalSessionAmount + totalServiceAmount) * 100,
      ) / 100;

    const includeZero =
      params.includeZeroSessions?.trim().toLowerCase() === 'true';
    const normalizedType = params.type?.trim().toUpperCase() || 'ALL';
    const normalizedSearch = params.search?.trim().toLowerCase() || '';

    const filteredItems = allItems.filter((item) => {
      if (!includeZero && item.transactionType === 'SESSION' && item.amount === 0) {
        return false;
      }
      if (normalizedType !== 'ALL' && item.transactionType !== normalizedType) {
        return false;
      }
      if (normalizedSearch) {
        const haystack =
          `${item.pcName} ${item.agentId} ${item.typeLabel} ${item.reasonLabel} ${item.statusLabel}`.toLowerCase();
        if (!haystack.includes(normalizedSearch)) {
          return false;
        }
      }
      return true;
    });

    return {
      period,
      anchorDate: this.formatDate(anchorDate),
      periodLabel: this.buildPeriodLabel(period, range.start, range.endExclusive),
      rangeStart: range.start.toISOString(),
      rangeEndExclusive: range.endExclusive.toISOString(),
      totalTopupAmount,
      totalSessionAmount,
      totalServiceAmount,
      totalGrand,
      totalCount: filteredItems.length,
      hiddenZeroSessionCount,
      items: filteredItems,
      serverTime: new Date().toISOString(),
    };
  }

  private asRecord(
    value: Prisma.JsonValue | null | undefined,
  ): Record<string, unknown> | null {
    if (!value || typeof value !== 'object' || Array.isArray(value)) {
      return null;
    }
    return value as Record<string, unknown>;
  }

  private translateClosedReason(reason: ClosedReason | null): string {
    if (reason === 'ADMIN_LOCK') {
      return 'Chốt phiên / Khóa tại quầy';
    }
    if (reason === 'AUTO_OFFLINE') {
      return 'Đóng tự động (Mất kết nối)';
    }
    if (reason === 'SYSTEM') {
      return 'Hệ thống tự đóng';
    }
    return 'Đã kết thúc phiên';
  }

  private cleanVietnameseReason(
    rawNote: string | undefined | null,
    actor: string | undefined | null,
    fallback: string,
  ): string {
    let text = (rawNote ?? '').trim();

    if (text) {
      text = text
        .replace(/^Nap tien\b/i, 'Nạp tiền')
        .replace(/^Dieu chinh so du\b/i, 'Điều chỉnh số dư')
        .replace(/^Tra lai tai quan\b/i, 'Hoàn tiền tại quầy')
        .replace(/^Cap nhat thong tin hoi vien\b/i, 'Cập nhật thông tin hội viên')
        .replace(/^Chuyen tien cho\b/i, 'Chuyển tiền cho')
        .replace(/^Nhan tien tu\b/i, 'Nhận tiền từ')
        .replace(/Auto-paid on session close/gi, 'Tự động thu khi chốt phiên')
        .replace(/\(admin\.desktop\)/gi, '(Quầy)')
        .replace(/\(admin\.web\)/gi, '(Quầy)')
        .replace(/\(admin\.local\)/gi, '(Quầy)')
        .replace(/\(client\.[^)]*\)/gi, '')
        .replace(/\(system\.[^)]*\)/gi, '')
        .trim();
    }

    if (!text) {
      text = fallback;
    }

    const cleanActor = (actor ?? '').trim();
    if (
      cleanActor &&
      cleanActor !== 'admin.desktop' &&
      cleanActor !== 'admin.web' &&
      cleanActor !== 'admin.local' &&
      cleanActor !== 'ADMIN' &&
      !cleanActor.startsWith('client.') &&
      !cleanActor.startsWith('system.') &&
      !text.includes(cleanActor)
    ) {
      text = `${text} (${cleanActor})`;
    }

    return text;
  }

  async logAppServerError(body: {
    title?: string;
    message?: string;
    source?: string;
    severity?: string;
  }) {
    const title = (body?.title ?? 'Lỗi ứng dụng Server Admin').trim().slice(0, 180);
    const message = (body?.message ?? '').trim().slice(0, 600);
    const appSource = (body?.source ?? 'Server.Admin.App').trim().slice(0, 80);

    await this.prisma.eventLog.create({
      data: {
        source: EventSource.ADMIN,
        eventType: 'server.app.error',
        payload: {
          title,
          message,
          appSource,
          severity: body?.severity ?? 'HIGH',
        },
      },
    });

    void sendTelegramAlertIfEnabled(
      this.prisma,
      'SYSTEM_ERROR',
      `🚨 <b>Cảnh báo lỗi ${appSource}</b>\n📌 ${title}\n📝 ${message.slice(0, 300)}`,
    );

    return { ok: true };
  }

  async getAnomalyAlerts(params?: {
    days?: string;
    category?: string;
    severity?: string;
    search?: string;
    limit?: string;
  }) {
    const parsedDays = Number(params?.days ?? 7);
    const days = Number.isFinite(parsedDays)
      ? Math.max(1, Math.min(90, Math.floor(parsedDays)))
      : 7;
    const parsedLimit = Number(params?.limit ?? 200);
    const limit = Number.isFinite(parsedLimit)
      ? Math.max(20, Math.min(500, Math.floor(parsedLimit)))
      : 200;

    const categoryFilter = (params?.category ?? 'ALL').trim().toUpperCase();
    const severityFilter = (params?.severity ?? 'ALL').trim().toUpperCase();
    const searchFilter = (params?.search ?? '').trim().toLowerCase();

    const now = new Date();
    const since = new Date(now.getTime() - days * 24 * 60 * 60 * 1000);

    const [transactions, serviceOrders, sessions, events, lastBackupEvent] =
      await Promise.all([
        this.prisma.memberTransaction.findMany({
          where: {
            type: { in: ['TOPUP', 'ADJUSTMENT'] },
            createdAt: { gte: since },
          },
          include: {
            member: {
              select: {
                id: true,
                username: true,
                fullName: true,
              },
            },
          },
          orderBy: { createdAt: 'desc' },
          take: 2000,
        }),
        this.prisma.pcServiceOrder.findMany({
          where: {
            createdAt: { gte: since },
          },
          include: {
            pc: {
              select: {
                id: true,
                name: true,
                agentId: true,
              },
            },
            serviceItem: {
              select: {
                name: true,
              },
            },
          },
          orderBy: { createdAt: 'desc' },
          take: 1000,
        }),
        this.prisma.session.findMany({
          where: {
            OR: [
              { status: 'ACTIVE' },
              { status: 'CLOSED', endedAt: { gte: since } },
            ],
          },
          include: {
            pc: {
              select: {
                id: true,
                name: true,
                agentId: true,
              },
            },
          },
          orderBy: { startedAt: 'desc' },
          take: 1000,
        }),
        this.prisma.eventLog.findMany({
          where: {
            createdAt: { gte: since },
            eventType: {
              notIn: [
                ReportsService.WEBSITE_VISIT_EVENT_TYPE,
                ReportsService.WEBSITE_LOG_SETTINGS_EVENT_TYPE,
              ],
            },
          },
          include: {
            pc: {
              select: {
                id: true,
                name: true,
                agentId: true,
              },
            },
          },
          orderBy: { createdAt: 'desc' },
          take: 3000,
        }),
        this.prisma.eventLog.findFirst({
          where: {
            eventType: 'backup.created',
          },
          orderBy: { createdAt: 'desc' },
          select: { createdAt: true },
        }),
      ]);

    const topups = transactions.filter((t) => t.type === 'TOPUP');
    const adjustments = transactions.filter((t) => {
      if (t.type !== 'ADJUSTMENT') return false;
      const absAmount = Math.abs(Number(t.amountDelta ?? 0));
      if (absAmount < 1000) return false; // skip 0đ loyalty ticks & tiny playtime ticks
      const actor = (t.createdBy ?? '').trim().toLowerCase();
      if (
        actor.startsWith('client.session') ||
        actor.startsWith('system.') ||
        actor.startsWith('loyalty') ||
        actor.includes('gcafe')
      ) {
        return false;
      }
      const lowerNote = (t.note ?? '').trim().toLowerCase();
      if (
        lowerNote.includes('tiền giờ') ||
        lowerNote.includes('tien gio') ||
        lowerNote.includes('giờ chơi') ||
        lowerNote.includes('gio choi') ||
        lowerNote.includes('tích lũy') ||
        lowerNote.includes('tich luy') ||
        lowerNote.includes('gcafe')
      ) {
        return false;
      }
      return true;
    });

    type AlertSeverity = 'CRITICAL' | 'HIGH' | 'MEDIUM';
    type AlertCategory =
      | 'TOPUP'
      | 'FINANCE_FRAUD'
      | 'LOGIN_CHURN'
      | 'LONG_PLAY'
      | 'PC_STABILITY'
      | 'CONFIG_CHANGE'
      | 'SECURITY'
      | 'SERVER_ERROR';

    const alerts: Array<{
      id: string;
      createdAt: string;
      severity: AlertSeverity;
      category: AlertCategory;
      categoryLabel: string;
      title: string;
      target: string;
      details: string;
      source: string;
    }> = [];

    // 1. High-value topups (>= 20,000 VND)
    for (const tx of topups) {
      const amount = Number(tx.amountDelta ?? 0);
      if (amount < 20000) continue;
      const username = tx.member?.username ?? 'Hội viên';
      const severity: AlertSeverity = amount >= 100000 ? 'CRITICAL' : 'HIGH';
      const actor = (tx.createdBy ?? '').trim();
      const channelLabel =
        actor === 'system.auto_approve'
          ? 'Tự duyệt máy trạm'
          : actor.startsWith('client.')
            ? 'Yêu cầu từ máy trạm'
            : 'Quầy / Admin';
      alerts.push({
        id: `topup-high-${tx.id}`,
        createdAt: tx.createdAt.toISOString(),
        severity,
        category: 'TOPUP',
        categoryLabel: 'Nạp tiền cao',
        title: `Nạp tiền mệnh giá cao: +${amount.toLocaleString('en-US')} VND`,
        target: `Hội viên ${username}`,
        details: `${channelLabel}${tx.note ? ` • ${tx.note}` : ''}`,
        source: 'Tài chính',
      });
    }

    // 2. Rapid topups (>= 3 topups in 15 minutes for same member)
    const topupsByMember = new Map<string, typeof topups>();
    for (const tx of topups) {
      const key = tx.memberId;
      const list = topupsByMember.get(key) ?? [];
      list.push(tx);
      topupsByMember.set(key, list);
    }

    for (const [memberId, list] of topupsByMember.entries()) {
      const sorted = [...list].sort(
        (a, b) => a.createdAt.getTime() - b.createdAt.getTime(),
      );
      let windowStart = 0;
      let lastAlertEndMs = 0;
      for (let i = 0; i < sorted.length; i++) {
        while (
          sorted[i].createdAt.getTime() -
            sorted[windowStart].createdAt.getTime() >
          15 * 60 * 1000
        ) {
          windowStart++;
        }
        const count = i - windowStart + 1;
        if (count >= 3 && sorted[i].createdAt.getTime() - lastAlertEndMs > 15 * 60 * 1000) {
          const slice = sorted.slice(windowStart, i + 1);
          const totalBurst = slice.reduce(
            (sum, item) => sum + Number(item.amountDelta ?? 0),
            0,
          );
          const spanMinutes = Math.max(
            1,
            Math.round(
              (sorted[i].createdAt.getTime() -
                sorted[windowStart].createdAt.getTime()) /
                60_000,
            ),
          );
          const username = sorted[i].member?.username ?? memberId;
          alerts.push({
            id: `topup-rapid-${memberId}-${sorted[i].createdAt.getTime()}`,
            createdAt: sorted[i].createdAt.toISOString(),
            severity: count >= 5 ? 'CRITICAL' : 'HIGH',
            category: 'TOPUP',
            categoryLabel: 'Nạp liên tục',
            title: `Nạp tiền liên tục ${count} lần trong ${spanMinutes} phút`,
            target: `Hội viên ${username}`,
            details: `Tổng cộng +${totalBurst.toLocaleString('en-US')} VND trong ${count} giao dịch liên tiếp.`,
            source: 'Tài chính',
          });
          lastAlertEndMs = sorted[i].createdAt.getTime();
        }
      }
    }

    // 3. Rapid login/logout churn (>= 4 login/logout events in 15 minutes)
    const authEventsByKey = new Map<
      string,
      Array<{ at: Date; username: string; pcName: string; eventType: string }>
    >();
    for (const ev of events) {
      if (
        ev.eventType !== 'member.login' &&
        ev.eventType !== 'member.logout' &&
        ev.eventType !== 'member.pc.presence'
      ) {
        continue;
      }
      const p = this.asRecord(ev.payload) ?? {};
      const username =
        (typeof p.username === 'string' && p.username.trim()) ||
        (typeof p.memberUsername === 'string' && p.memberUsername.trim()) ||
        '';
      if (!username) continue;
      const pcName = ev.pc ? `${ev.pc.name} (${ev.pc.agentId})` : 'Máy trạm';
      const key = username.toLowerCase();
      const list = authEventsByKey.get(key) ?? [];
      list.push({ at: ev.createdAt, username, pcName, eventType: ev.eventType });
      authEventsByKey.set(key, list);
    }

    for (const [key, list] of authEventsByKey.entries()) {
      const sorted = [...list].sort((a, b) => a.at.getTime() - b.at.getTime());
      let windowStart = 0;
      let lastAlertEndMs = 0;
      for (let i = 0; i < sorted.length; i++) {
        while (
          sorted[i].at.getTime() - sorted[windowStart].at.getTime() >
          15 * 60 * 1000
        ) {
          windowStart++;
        }
        const count = i - windowStart + 1;
        if (count >= 4 && sorted[i].at.getTime() - lastAlertEndMs > 15 * 60 * 1000) {
          const spanMinutes = Math.max(
            1,
            Math.round(
              (sorted[i].at.getTime() - sorted[windowStart].at.getTime()) /
                60_000,
            ),
          );
          alerts.push({
            id: `auth-churn-${key}-${sorted[i].at.getTime()}`,
            createdAt: sorted[i].at.toISOString(),
            severity: count >= 8 ? 'HIGH' : 'MEDIUM',
            category: 'LOGIN_CHURN',
            categoryLabel: 'Đăng nhập/xuất',
            title: `Đăng nhập / đăng xuất liên tục (${count} lượt / ${spanMinutes} phút)`,
            target: `Hội viên ${sorted[i].username} • ${sorted[i].pcName}`,
            details: `Phát hiện tần suất đăng nhập/đăng xuất bất thường trong khoảng thời gian ngắn.`,
            source: 'Hành vi',
          });
          lastAlertEndMs = sorted[i].at.getTime();
        }
      }
    }

    // 4. Long continuous play sessions (>= 4 hours without break)
    for (const s of sessions) {
      const endMs = s.endedAt ? s.endedAt.getTime() : now.getTime();
      const durationSeconds =
        s.durationSeconds !== null && s.durationSeconds !== undefined && s.endedAt
          ? Math.max(0, s.durationSeconds)
          : Math.max(0, Math.floor((endMs - s.startedAt.getTime()) / 1000));
      const totalMinutes = Math.floor(durationSeconds / 60);
      if (totalMinutes < 240) continue; // < 4 hours

      const hours = Math.floor(totalMinutes / 60);
      const mins = totalMinutes % 60;
      const pcName = s.pc ? `${s.pc.name} (${s.pc.agentId})` : 'Máy trạm';
      const isOngoing = s.status === 'ACTIVE';
      alerts.push({
        id: `long-play-${s.id}`,
        createdAt: (s.endedAt ?? now).toISOString(),
        severity: totalMinutes >= 480 ? 'HIGH' : 'MEDIUM',
        category: 'LONG_PLAY',
        categoryLabel: 'Chơi quá giờ',
        title: isOngoing
          ? `Đang chơi liên tục ${hours}g ${mins}p chưa nghỉ`
          : `Phiên chơi kéo dài ${hours}g ${mins}p không nghỉ`,
        target: pcName,
        details: isOngoing
          ? `Bắt đầu từ ${s.startedAt.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' })} — phiên vẫn đang hoạt động.`
          : `Phiên kéo dài ${totalMinutes} phút liên tục.`,
        source: 'Sức khỏe / Phiên',
      });
    }

    // 5. Security / Attack / Suspicious events & 6. Server / App Errors
    for (const ev of events) {
      const t = ev.eventType.toLowerCase();
      const p = this.asRecord(ev.payload) ?? {};
      const pcName = ev.pc ? `${ev.pc.name} (${ev.pc.agentId})` : 'Server';

      if (
        t === 'security.attack' ||
        t.includes('bruteforce') ||
        t.includes('unauthorized') ||
        t.includes('rate_limit') ||
        t === 'auth.login.failed' ||
        t === 'member.login.failed'
      ) {
        const ip = typeof p.ip === 'string' ? p.ip : '';
        const path = typeof p.path === 'string' ? p.path : '';
        const hits = typeof p.hitCountInMinute === 'number' ? p.hitCountInMinute : 0;
        const msg = typeof p.message === 'string' ? p.message : '';
        alerts.push({
          id: `sec-${ev.id}`,
          createdAt: ev.createdAt.toISOString(),
          severity: t === 'security.attack' || hits >= 5 ? 'CRITICAL' : 'HIGH',
          category: 'SECURITY',
          categoryLabel: 'Bảo mật / Tấn công',
          title:
            t === 'security.attack'
              ? `Nghi vấn tấn công / truy cập trái phép (${hits || 1} lần/phút)`
              : `Cảnh báo bảo mật: ${ev.eventType}`,
          target: ip ? `IP ${ip}` : pcName,
          details: [path ? `Đường dẫn: ${path}` : '', msg]
            .filter(Boolean)
            .join(' • ') || 'Phát hiện truy cập bất thường hoặc sai khóa xác thực.',
          source: 'Bảo mật',
        });
        continue;
      }

      if (
        t === 'server.error' ||
        t === 'server.app.error' ||
        t === 'backup.failed' ||
        t === 'command.failed' ||
        t.endsWith('.failed') ||
        t.endsWith('.error')
      ) {
        const path = typeof p.path === 'string' ? p.path : '';
        const statusCode =
          typeof p.statusCode === 'number' ? `HTTP ${p.statusCode}` : '';
        const customTitle = typeof p.title === 'string' ? p.title : '';
        const msg =
          (typeof p.message === 'string' && p.message) ||
          (typeof p.error === 'string' && p.error) ||
          (typeof p.reason === 'string' && p.reason) ||
          '';

        alerts.push({
          id: `err-${ev.id}`,
          createdAt: ev.createdAt.toISOString(),
          severity:
            t === 'server.error' || t === 'server.app.error'
              ? 'CRITICAL'
              : 'HIGH',
          category: 'SERVER_ERROR',
          categoryLabel: 'Lỗi App Server',
          title:
            customTitle ||
            (t === 'backup.failed'
              ? 'Sao lưu dữ liệu thất bại'
              : t === 'command.failed'
                ? 'Thực thi lệnh máy trạm thất bại'
                : `Lỗi hệ thống ${statusCode || ev.eventType}`),
          target:
            typeof p.appSource === 'string' && p.appSource
              ? p.appSource
              : pcName,
          details:
            [statusCode, path, msg].filter(Boolean).join(' • ') ||
            `Sự kiện lỗi: ${ev.eventType}`,
          source: t === 'server.app.error' ? 'Server App' : 'Backend',
        });
      }
    }

    // 6. Anti-fraud: Large or rapid balance adjustments / withdrawals / transfers
    const adjustmentsByMember = new Map<string, typeof adjustments>();
    for (const tx of adjustments) {
      const amount = Number(tx.amountDelta ?? 0);
      const absAmount = Math.abs(amount);
      const username = tx.member?.username ?? 'Hội viên';
      const list = adjustmentsByMember.get(tx.memberId) ?? [];
      list.push(tx);
      adjustmentsByMember.set(tx.memberId, list);

      if (absAmount >= 20000) {
        const sign = amount < 0 ? '-' : '+';
        const lowerNote = (tx.note ?? '').toLowerCase();
        const actionLabel = lowerNote.includes('chuyen tien') || lowerNote.includes('chuyển tiền')
          ? 'Chuyển tiền mệnh giá lớn'
          : lowerNote.includes('rut') || lowerNote.includes('rút') || lowerNote.includes('hoan') || lowerNote.includes('hoàn')
            ? 'Rút / Hoàn tiền mệnh giá lớn'
            : 'Điều chỉnh số dư mệnh giá lớn';
        alerts.push({
          id: `adj-high-${tx.id}`,
          createdAt: tx.createdAt.toISOString(),
          severity: absAmount >= 100000 ? 'CRITICAL' : 'HIGH',
          category: 'FINANCE_FRAUD',
          categoryLabel: 'Chống thất thoát',
          title: `${actionLabel}: ${sign}${absAmount.toLocaleString('en-US')} VND`,
          target: `Hội viên ${username}`,
          details: `${tx.createdBy || 'Admin'}${tx.note ? ` • ${tx.note}` : ''}`,
          source: 'Tài chính',
        });
      }
    }

    for (const [memberId, list] of adjustmentsByMember.entries()) {
      const sorted = [...list].sort(
        (a, b) => a.createdAt.getTime() - b.createdAt.getTime(),
      );
      let windowStart = 0;
      let lastAlertEndMs = 0;
      for (let i = 0; i < sorted.length; i++) {
        while (
          sorted[i].createdAt.getTime() -
            sorted[windowStart].createdAt.getTime() >
          30 * 60 * 1000
        ) {
          windowStart++;
        }
        const count = i - windowStart + 1;
        if (count >= 3 && sorted[i].createdAt.getTime() - lastAlertEndMs > 30 * 60 * 1000) {
          const username = sorted[i].member?.username ?? memberId;
          const totalAbs = sorted
            .slice(windowStart, i + 1)
            .reduce((sum, item) => sum + Math.abs(Number(item.amountDelta ?? 0)), 0);
          alerts.push({
            id: `adj-rapid-${memberId}-${sorted[i].createdAt.getTime()}`,
            createdAt: sorted[i].createdAt.toISOString(),
            severity: 'HIGH',
            category: 'FINANCE_FRAUD',
            categoryLabel: 'Chống thất thoát',
            title: `Điều chỉnh / rút / chuyển tiền liên tục (${count} lần / 30 phút)`,
            target: `Hội viên ${username}`,
            details: `Tổng giá trị biến động ${totalAbs.toLocaleString('en-US')} VND trong ${count} giao dịch liên tiếp.`,
            source: 'Tài chính',
          });
          lastAlertEndMs = sorted[i].createdAt.getTime();
        }
      }
    }

    // 7. Anti-fraud: High-value service orders on a PC (>= 50,000 VND within session / 2h window)
    const serviceGroups = new Map<
      string,
      { pcName: string; total: number; count: number; latestAt: Date; items: string[] }
    >();
    for (const order of serviceOrders) {
      const pcName = order.pc ? `${order.pc.name} (${order.pc.agentId})` : 'Máy trạm';
      const bucketKey = order.sessionId
        ? `sess:${order.sessionId}`
        : `pc:${order.pcId}:${Math.floor(order.createdAt.getTime() / (2 * 60 * 60 * 1000))}`;
      const g = serviceGroups.get(bucketKey) ?? {
        pcName,
        total: 0,
        count: 0,
        latestAt: order.createdAt,
        items: [],
      };
      g.total += Number(order.lineTotal ?? 0);
      g.count += Math.max(1, order.quantity);
      if (order.createdAt > g.latestAt) g.latestAt = order.createdAt;
      if (g.items.length < 4 && order.serviceItem?.name) {
        g.items.push(`${order.serviceItem.name} x${order.quantity}`);
      }
      serviceGroups.set(bucketKey, g);
    }
    for (const [key, g] of serviceGroups.entries()) {
      if (g.total < 50000) continue;
      alerts.push({
        id: `svc-high-${key}`,
        createdAt: g.latestAt.toISOString(),
        severity: g.total >= 150000 ? 'HIGH' : 'MEDIUM',
        category: 'FINANCE_FRAUD',
        categoryLabel: 'Dịch vụ cao',
        title: `Gọi dịch vụ giá trị cao: ${g.total.toLocaleString('en-US')} VND`,
        target: g.pcName,
        details: `${g.count} món (${g.items.join(', ')}) — cần theo dõi thanh toán.`,
        source: 'Dịch vụ',
      });
    }

    // 8. Anti-fraud: Long Admin PC sessions (>= 30 minutes)
    const adminPresenceByPc = new Map<string, number[]>();
    for (const ev of events) {
      if (ev.eventType.toLowerCase() !== 'admin.pc.presence' || !ev.pcId) continue;
      const p = this.asRecord(ev.payload) ?? {};
      if (p.isActive !== true) continue;
      const list = adminPresenceByPc.get(ev.pcId) ?? [];
      list.push(ev.createdAt.getTime());
      adminPresenceByPc.set(ev.pcId, list);
    }

    for (const s of sessions) {
      const presenceTimes = adminPresenceByPc.get(s.pcId);
      if (!presenceTimes || presenceTimes.length === 0) continue;

      const startMs = s.startedAt.getTime();
      const endMs = s.endedAt ? s.endedAt.getTime() : now.getTime();
      const isAdminSession = presenceTimes.some(
        (tMs) => tMs >= startMs - 60_000 && tMs <= endMs + 5_000,
      );
      if (!isAdminSession) continue;

      const durationSeconds =
        s.durationSeconds !== null && s.durationSeconds !== undefined && s.endedAt
          ? Math.max(0, s.durationSeconds)
          : Math.max(0, Math.floor((endMs - startMs) / 1000));
      const totalMinutes = Math.floor(durationSeconds / 60);
      if (totalMinutes < 30) continue; // Ignore quick maintenance/test unlocks (< 30 mins)

      const hours = Math.floor(totalMinutes / 60);
      const mins = totalMinutes % 60;
      const durationText = hours > 0 ? `${hours}g ${mins}p` : `${mins} phút`;
      const pcName = s.pc ? `${s.pc.name} (${s.pc.agentId})` : 'Máy trạm';
      const isOngoing = s.status === 'ACTIVE';

      alerts.push({
        id: `admin-long-${s.id}`,
        createdAt: (s.endedAt ?? now).toISOString(),
        severity: totalMinutes >= 120 ? 'HIGH' : 'MEDIUM',
        category: 'FINANCE_FRAUD',
        categoryLabel: 'Phiên Admin dài',
        title: isOngoing
          ? `Đang mở máy Admin liên tục ${durationText} (miễn phí)`
          : `Phiên mở máy Admin kéo dài ${durationText} (miễn phí)`,
        target: pcName,
        details: isOngoing
          ? `Bắt đầu từ ${s.startedAt.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' })} — phiên Admin vẫn đang chạy.`
          : `Phiên miễn phí kéo dài ${totalMinutes} phút — kiểm tra tránh thất thoát giờ chơi.`,
        source: 'Kiểm soát nội bộ',
      });
    }

    // 9. PC frequent disconnects & 10. Sensitive config changes
    const offlineByPc = new Map<string, Array<{ at: Date; pcName: string }>>();
    for (const ev of events) {
      const t = ev.eventType.toLowerCase();
      const p = this.asRecord(ev.payload) ?? {};
      const pcName = ev.pc ? `${ev.pc.name} (${ev.pc.agentId})` : 'Máy trạm';

      // PC abrupt disconnects
      if (
        t === 'session.closed.auto_offline' ||
        t === 'session.preserved.offline_vip' ||
        (t === 'pc.status.changed' &&
          typeof p.to === 'string' &&
          p.to.toUpperCase() === 'OFFLINE')
      ) {
        if (ev.pcId) {
          const list = offlineByPc.get(ev.pcId) ?? [];
          list.push({ at: ev.createdAt, pcName });
          offlineByPc.set(ev.pcId, list);
        }
      }

      // Sensitive config changes & restore
      if (
        t === 'backup.restored' ||
        t.includes('password') ||
        t.includes('pricing.') ||
        t.includes('member.deleted') ||
        t.includes('promotion.')
      ) {
        alerts.push({
          id: `cfg-${ev.id}`,
          createdAt: ev.createdAt.toISOString(),
          severity: t === 'backup.restored' ? 'CRITICAL' : 'HIGH',
          category: 'CONFIG_CHANGE',
          categoryLabel: 'Cấu hình nhạy cảm',
          title:
            t === 'backup.restored'
              ? 'Khôi phục cơ sở dữ liệu từ file backup'
              : `Thay đổi cấu hình quan trọng (${ev.eventType})`,
          target: pcName === 'Máy trạm' ? 'Hệ thống' : pcName,
          details:
            (typeof p.sourceFileName === 'string' && `File: ${p.sourceFileName}`) ||
            (typeof p.requestedBy === 'string' && `Thực hiện bởi: ${p.requestedBy}`) ||
            'Ghi nhận thay đổi cấu hình nhạy cảm cần chủ quán nắm thông tin.',
          source: 'Hệ thống',
        });
      }
    }

    for (const [pcId, list] of offlineByPc.entries()) {
      const sorted = [...list].sort((a, b) => a.at.getTime() - b.at.getTime());
      let windowStart = 0;
      let lastAlertEndMs = 0;
      for (let i = 0; i < sorted.length; i++) {
        while (
          sorted[i].at.getTime() - sorted[windowStart].at.getTime() >
          60 * 60 * 1000
        ) {
          windowStart++;
        }
        const count = i - windowStart + 1;
        if (count >= 3 && sorted[i].at.getTime() - lastAlertEndMs > 60 * 60 * 1000) {
          alerts.push({
            id: `pc-drop-${pcId}-${sorted[i].at.getTime()}`,
            createdAt: sorted[i].at.toISOString(),
            severity: count >= 5 ? 'CRITICAL' : 'HIGH',
            category: 'PC_STABILITY',
            categoryLabel: 'Rớt máy liên tục',
            title: `Máy trạm mất kết nối / tắt ngang ${count} lần trong 1 giờ`,
            target: sorted[i].pcName,
            details: 'Kiểm tra dây mạng LAN, nguồn điện hoặc khách tắt nóng / can thiệp app máy trạm.',
            source: 'Máy trạm',
          });
          lastAlertEndMs = sorted[i].at.getTime();
        }
      }
    }

    // 11. Stale backup alert (> 48h without successful backup)
    if (
      !lastBackupEvent ||
      now.getTime() - lastBackupEvent.createdAt.getTime() > 48 * 60 * 60 * 1000
    ) {
      const hoursAgo = lastBackupEvent
        ? Math.floor((now.getTime() - lastBackupEvent.createdAt.getTime()) / (60 * 60 * 1000))
        : null;
      alerts.push({
        id: 'backup-stale-check',
        createdAt: now.toISOString(),
        severity: 'HIGH',
        category: 'SERVER_ERROR',
        categoryLabel: 'Thiếu Backup',
        title: hoursAgo
          ? `Đã ${hoursAgo} giờ chưa có bản Backup thành công`
          : 'Chưa có bản Backup dữ liệu nào được ghi nhận',
        target: 'Cơ sở dữ liệu',
        details: 'Khuyến nghị kiểm tra lại mục Cài đặt → Backup để đảm bảo an toàn dữ liệu phòng máy.',
        source: 'Hệ thống',
      });
    }

    // Sort newest first
    alerts.sort((a, b) => b.createdAt.localeCompare(a.createdAt));

    const summary = {
      total: alerts.length,
      critical: alerts.filter((a) => a.severity === 'CRITICAL').length,
      high: alerts.filter((a) => a.severity === 'HIGH').length,
      medium: alerts.filter((a) => a.severity === 'MEDIUM').length,
      topupAlerts: alerts.filter(
        (a) => a.category === 'TOPUP' || a.category === 'FINANCE_FRAUD',
      ).length,
      securityAlerts: alerts.filter(
        (a) => a.category === 'SECURITY' || a.category === 'CONFIG_CHANGE',
      ).length,
      serverErrorAlerts: alerts.filter(
        (a) => a.category === 'SERVER_ERROR' || a.category === 'PC_STABILITY',
      ).length,
      behaviorAlerts: alerts.filter(
        (a) => a.category === 'LOGIN_CHURN' || a.category === 'LONG_PLAY',
      ).length,
    };

    const filtered = alerts.filter((item) => {
      if (categoryFilter !== 'ALL' && item.category !== categoryFilter) {
        return false;
      }
      if (severityFilter !== 'ALL' && item.severity !== severityFilter) {
        return false;
      }
      if (searchFilter) {
        const hay =
          `${item.title} ${item.target} ${item.details} ${item.categoryLabel} ${item.source}`.toLowerCase();
        if (!hay.includes(searchFilter)) {
          return false;
        }
      }
      return true;
    });

    return {
      days,
      summary,
      total: filtered.length,
      items: filtered.slice(0, limit),
      serverTime: now.toISOString(),
    };
  }
}

