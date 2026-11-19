import { Injectable } from '@nestjs/common';
import { Cron, CronExpression } from '@nestjs/schedule';
import { EventSource, Prisma } from '@prisma/client';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';
import {
  IngestWebsiteLogsDto,
  WebsiteLogEntryDto,
} from './dto/ingest-website-logs.dto';
import { QueryWebsiteLogsDto } from './dto/query-website-logs.dto';
import { UpdateWebsiteLogSettingsDto } from './dto/update-website-log-settings.dto';

type WebsiteLogSettings = {
  enabled: boolean;
  updatedAt: string;
  updatedBy: string;
};

const WEBSITE_VISIT_EVENT_TYPE = 'website.visit';
const WEBSITE_LOG_SETTINGS_KEY = 'website.log.settings';
const WEBSITE_LOG_SETTINGS_EVENT_TYPE = 'website.log.settings';
const WEBSITE_LOG_SETTINGS_UPDATED_EVENT_TYPE = 'website.log.settings.updated';
const DEFAULT_UPDATED_BY = 'admin.desktop';
const WEBSITE_LOG_RETENTION_DAYS = 30;
const DEDUP_WINDOW_MS = 15_000;

const NOISE_DOMAINS = [
  'ntp.msn.com',
  'edgeservices.bing.com',
  'msftconnecttest.com',
  'msftncsi.com',
  'gstatic.com',
  'googleapis.com',
  'googleusercontent.com',
  'doubleclick.net',
  'googlesyndication.com',
  'cloudflareinsights.com',
  'fbcdn.net',
  'ytimg.com',
  'ggpht.com',
] as const;

@Injectable()
export class WebsiteLogsService {
  constructor(
    private readonly prisma: PrismaService,
    private readonly realtime: RealtimeService,
  ) {}

  async getSettings(): Promise<WebsiteLogSettings> {
    const settingRow = await this.prisma.appSetting.findUnique({
      where: { key: WEBSITE_LOG_SETTINGS_KEY },
    });

    if (settingRow?.value) {
      try {
        const parsed = JSON.parse(settingRow.value) as Record<string, unknown>;
        if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
          return {
            enabled: this.readBool(parsed, 'enabled', false),
            updatedAt:
              this.readString(parsed, 'updatedAt') ??
              settingRow.updatedAt.toISOString(),
            updatedBy:
              this.readString(parsed, 'updatedBy') ?? DEFAULT_UPDATED_BY,
          };
        }
      } catch {
        // Fallback to historical eventLog below if JSON is malformed.
      }
    }

    const latest = await this.prisma.eventLog.findFirst({
      where: {
        eventType: WEBSITE_LOG_SETTINGS_EVENT_TYPE,
      },
      orderBy: {
        createdAt: 'desc',
      },
    });

    if (!latest) {
      return {
        enabled: false,
        updatedAt: new Date(0).toISOString(),
        updatedBy: 'system.default',
      };
    }

    const payload = this.readPayloadObject(latest.payload);
    const enabled = payload ? this.readBool(payload, 'enabled', false) : false;
    const updatedBy =
      (payload ? this.readString(payload, 'updatedBy') : null) ??
      DEFAULT_UPDATED_BY;

    return {
      enabled,
      updatedAt: latest.createdAt.toISOString(),
      updatedBy,
    };
  }

  async updateSettings(
    payload: UpdateWebsiteLogSettingsDto,
  ): Promise<WebsiteLogSettings> {
    const current = await this.getSettings();
    const enabled = payload.enabled ?? current.enabled;
    const updatedBy = payload.updatedBy?.trim() || DEFAULT_UPDATED_BY;
    const updatedAt = new Date().toISOString();

    const settings: WebsiteLogSettings = {
      enabled,
      updatedAt,
      updatedBy,
    };

    await this.prisma.appSetting.upsert({
      where: { key: WEBSITE_LOG_SETTINGS_KEY },
      create: {
        key: WEBSITE_LOG_SETTINGS_KEY,
        value: JSON.stringify(settings),
      },
      update: {
        value: JSON.stringify(settings),
      },
    });

    await this.prisma.eventLog.create({
      data: {
        source: EventSource.ADMIN,
        eventType: WEBSITE_LOG_SETTINGS_UPDATED_EVENT_TYPE,
        payload: {
          enabled,
          updatedBy,
          at: updatedAt,
        },
      },
    });

    this.realtime.emitToAll('website.log.settings.changed', settings);

    return settings;
  }

  async ingestLogs(payload: IngestWebsiteLogsDto) {
    const settings = await this.getSettings();
    if (!settings.enabled) {
      return {
        accepted: 0,
        ignored: true,
        reason: 'WEBSITE_LOG_DISABLED',
        serverTime: new Date().toISOString(),
      };
    }

    const agentId = payload.agentId.trim();
    const pc = await this.prisma.pc.findFirst({
      where: {
        agentId: {
          equals: agentId,
          mode: 'insensitive',
        },
      },
      select: { id: true, name: true, agentId: true },
    });

    if (!pc) {
      return {
        accepted: 0,
        ignored: true,
        reason: 'PC_NOT_FOUND',
        serverTime: new Date().toISOString(),
      };
    }

    const normalizedCandidates = payload.entries
      .map((entry) => this.normalizeEntry(entry))
      .filter((item): item is NonNullable<typeof item> => item !== null);

    if (normalizedCandidates.length === 0) {
      return {
        accepted: 0,
        ignored: true,
        reason: 'NO_VALID_ENTRIES',
        serverTime: new Date().toISOString(),
      };
    }

    const recentEvents = await this.prisma.eventLog.findMany({
      where: {
        pcId: pc.id,
        eventType: WEBSITE_VISIT_EVENT_TYPE,
      },
      orderBy: { createdAt: 'desc' },
      take: 100,
      select: {
        payload: true,
        createdAt: true,
      },
    });

    const knownEntries: Array<{
      domain: string;
      url: string;
      visitedAt: string;
      visitedAtMs: number;
    }> = [];

    for (const recent of recentEvents) {
      const obj = this.readPayloadObject(recent.payload);
      if (!obj) continue;
      const domain = (this.readString(obj, 'domain') ?? '').toLowerCase();
      const url = this.readString(obj, 'url') ?? '';
      const visitedAt =
        this.readString(obj, 'visitedAt') ?? recent.createdAt.toISOString();
      const visitedAtMs = new Date(visitedAt).getTime();
      if (domain && url && !Number.isNaN(visitedAtMs)) {
        knownEntries.push({ domain, url, visitedAt, visitedAtMs });
      }
    }

    const acceptedEntries: Array<NonNullable<ReturnType<WebsiteLogsService['normalizeEntry']>>> = [];

    for (const candidate of normalizedCandidates) {
      const candidateMs = new Date(candidate.visitedAt).getTime();
      const isDuplicate = knownEntries.some((existing) => {
        if (
          existing.url === candidate.url &&
          existing.visitedAt === candidate.visitedAt
        ) {
          return true;
        }
        if (
          existing.domain === candidate.domain &&
          existing.url === candidate.url &&
          !Number.isNaN(candidateMs) &&
          Math.abs(existing.visitedAtMs - candidateMs) <= DEDUP_WINDOW_MS
        ) {
          return true;
        }
        return false;
      });

      if (isDuplicate) {
        continue;
      }

      acceptedEntries.push(candidate);
      knownEntries.push({
        domain: candidate.domain,
        url: candidate.url,
        visitedAt: candidate.visitedAt,
        visitedAtMs: candidateMs,
      });
    }

    if (acceptedEntries.length === 0) {
      return {
        accepted: 0,
        ignored: true,
        reason: 'DUPLICATE_ENTRIES',
        serverTime: new Date().toISOString(),
      };
    }

    const rows = acceptedEntries.map((entry) => ({
      source: EventSource.CLIENT,
      eventType: WEBSITE_VISIT_EVENT_TYPE,
      pcId: pc.id,
      payload: {
        domain: entry.domain,
        url: entry.url,
        title: entry.title,
        browser: entry.browser,
        visitedAt: entry.visitedAt,
      } as Prisma.InputJsonValue,
    }));

    await this.prisma.eventLog.createMany({
      data: rows,
    });

    return {
      accepted: rows.length,
      ignored: false,
      pcId: pc.id,
      pcName: pc.name,
      agentId: pc.agentId,
      serverTime: new Date().toISOString(),
    };
  }

  async getLogs(query: QueryWebsiteLogsDto) {
    const limit = this.parseLimit(query.limit);
    let targetPcId: string | undefined;

    if (query.pcId?.trim()) {
      const pc = await this.prisma.pc.findUnique({
        where: { id: query.pcId.trim() },
        select: { id: true },
      });
      if (!pc) {
        return {
          items: [],
          total: 0,
          serverTime: new Date().toISOString(),
        };
      }
      targetPcId = pc.id;
    } else if (query.agentId?.trim()) {
      const pc = await this.prisma.pc.findFirst({
        where: {
          agentId: {
            equals: query.agentId.trim(),
            mode: 'insensitive',
          },
        },
        select: { id: true },
      });
      if (!pc) {
        return {
          items: [],
          total: 0,
          serverTime: new Date().toISOString(),
        };
      }
      targetPcId = pc.id;
    }

    const fromDate = this.parseQueryDate(query.from, false);
    const toDate = this.parseQueryDate(query.to, true, fromDate);

    const where: Prisma.EventLogWhereInput = {
      eventType: WEBSITE_VISIT_EVENT_TYPE,
    };
    if (targetPcId) {
      where.pcId = targetPcId;
    }

    if (fromDate || toDate) {
      where.createdAt = {
        gte: fromDate
          ? new Date(fromDate.getTime() - 3 * 60 * 60 * 1000)
          : undefined,
        lte: toDate
          ? new Date(toDate.getTime() + 3 * 60 * 60 * 1000)
          : undefined,
      };
    }

    const search = query.search?.trim().toLowerCase() ?? '';
    const fetchTake =
      search || fromDate || toDate
        ? Math.max(limit * 10, 5000)
        : Math.max(limit * 2, 1000);

    const [events, rawTotalCount] = await Promise.all([
      this.prisma.eventLog.findMany({
        where,
        include: {
          pc: {
            select: {
              id: true,
              name: true,
              agentId: true,
            },
          },
        },
        orderBy: {
          createdAt: 'desc',
        },
        take: fetchTake,
      }),
      !search && !fromDate && !toDate
        ? this.prisma.eventLog.count({ where })
        : Promise.resolve(-1),
    ]);

    const fromMs = fromDate ? fromDate.getTime() : null;
    const toMs = toDate ? toDate.getTime() : null;

    const matched = events
      .map((item) => this.mapLogItem(item))
      .filter((item) => {
        if (fromMs !== null || toMs !== null) {
          const visitedMs = new Date(item.visitedAt).getTime();
          if (Number.isNaN(visitedMs)) {
            return false;
          }
          if (fromMs !== null && visitedMs < fromMs) {
            return false;
          }
          if (toMs !== null && visitedMs >= toMs) {
            return false;
          }
        }

        if (search) {
          const haystack =
            `${item.domain} ${item.url} ${item.title} ${item.browser} ${item.pcName ?? ''} ${item.agentId ?? ''}`.toLowerCase();
          if (!haystack.includes(search)) {
            return false;
          }
        }

        return true;
      })
      .sort(
        (a, b) =>
          new Date(b.visitedAt).getTime() - new Date(a.visitedAt).getTime(),
      );

    const total = rawTotalCount >= 0 ? rawTotalCount : matched.length;

    return {
      items: matched.slice(0, limit),
      total,
      serverTime: new Date().toISOString(),
    };
  }

  async clearLogs() {
    const result = await this.prisma.eventLog.deleteMany({
      where: {
        eventType: WEBSITE_VISIT_EVENT_TYPE,
      },
    });

    const clearedAt = new Date().toISOString();
    this.realtime.emitToAll('website.logs.cleared', {
      deletedCount: result.count,
      clearedAt,
    });

    return {
      deletedCount: result.count,
      clearedAt,
      serverTime: clearedAt,
    };
  }

  @Cron(CronExpression.EVERY_DAY_AT_3AM)
  async cleanupOldWebsiteLogsDaily(): Promise<void> {
    try {
      const cutoff = new Date(
        Date.now() - WEBSITE_LOG_RETENTION_DAYS * 24 * 60 * 60 * 1000,
      );
      await this.prisma.eventLog.deleteMany({
        where: {
          eventType: WEBSITE_VISIT_EVENT_TYPE,
          createdAt: {
            lt: cutoff,
          },
        },
      });
    } catch {
      // Ignore scheduler errors to avoid crashing the process.
    }
  }

  private parseQueryDate(
    raw: string | undefined,
    isEndBoundary: boolean,
    fromDate?: Date | null,
  ): Date | null {
    const trimmed = raw?.trim();
    if (!trimmed) {
      return null;
    }

    // YYYY-MM-DD (date-only string -> local calendar day)
    const ymdMatch = /^(\d{4})-(\d{2})-(\d{2})$/.exec(trimmed);
    if (ymdMatch) {
      const y = Number(ymdMatch[1]);
      const m = Number(ymdMatch[2]);
      const d = Number(ymdMatch[3]);
      const date = new Date(y, m - 1, isEndBoundary ? d + 1 : d, 0, 0, 0, 0);
      return Number.isNaN(date.getTime()) ? null : date;
    }

    // Local ISO date-time without timezone suffix (e.g. yyyy-MM-ddTHH:mm:ss)
    const localIsoMatch =
      /^(\d{4})-(\d{2})-(\d{2})[T\s](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d{1,3}))?)?$/.exec(
        trimmed,
      );
    if (localIsoMatch) {
      const y = Number(localIsoMatch[1]);
      const m = Number(localIsoMatch[2]);
      const d = Number(localIsoMatch[3]);
      const hh = Number(localIsoMatch[4]);
      const mm = Number(localIsoMatch[5]);
      const ss = Number(localIsoMatch[6] ?? '0');
      const ms = Number((localIsoMatch[7] ?? '0').padEnd(3, '0'));
      const date = new Date(y, m - 1, d, hh, mm, ss, ms);
      if (Number.isNaN(date.getTime())) {
        return null;
      }
      if (isEndBoundary && fromDate && date.getTime() === fromDate.getTime()) {
        date.setDate(date.getDate() + 1);
      }
      return date;
    }

    const parsed = new Date(trimmed);
    if (Number.isNaN(parsed.getTime())) {
      return null;
    }
    if (isEndBoundary && fromDate && parsed.getTime() === fromDate.getTime()) {
      const next = new Date(parsed);
      next.setDate(next.getDate() + 1);
      return next;
    }
    return parsed;
  }

  private normalizeEntry(entry: WebsiteLogEntryDto) {
    const domain =
      this.normalizeDomain(entry.domain) ??
      this.normalizeDomain(this.extractDomainFromUrl(entry.url));
    if (!domain || this.isNoiseOrPrivateDomain(domain)) {
      return null;
    }

    const url = this.normalizeText(entry.url, 400) ?? `http://${domain}`;
    const title = this.normalizeText(entry.title, 200) ?? null;
    const browser = this.normalizeText(entry.browser, 80) ?? 'unknown';
    const visitedAt = this.normalizeVisitedAt(entry.visitedAt);

    return {
      domain,
      url,
      title,
      browser,
      visitedAt,
    };
  }

  private isNoiseOrPrivateDomain(domain: string): boolean {
    if (domain === 'localhost') {
      return true;
    }

    for (const noise of NOISE_DOMAINS) {
      if (domain === noise || domain.endsWith(`.${noise}`)) {
        return true;
      }
    }

    const ipv4Match = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(
      domain,
    );
    if (ipv4Match) {
      const a = Number(ipv4Match[1]);
      const b = Number(ipv4Match[2]);
      if (
        a === 0 ||
        a === 10 ||
        a === 127 ||
        (a === 169 && b === 254) ||
        (a === 172 && b >= 16 && b <= 31) ||
        (a === 192 && b === 168)
      ) {
        return true;
      }
    }

    return false;
  }

  private normalizeVisitedAt(value?: string): string {
    if (!value) {
      return new Date().toISOString();
    }

    const parsed = new Date(value);
    return Number.isNaN(parsed.getTime())
      ? new Date().toISOString()
      : parsed.toISOString();
  }

  private normalizeText(
    value: string | undefined,
    maxLength: number,
  ): string | null {
    if (!value) {
      return null;
    }

    const trimmed = value.trim();
    if (!trimmed) {
      return null;
    }

    if (trimmed.length <= maxLength) {
      return trimmed;
    }

    return trimmed.slice(0, maxLength);
  }

  private extractDomainFromUrl(rawUrl?: string): string | null {
    if (!rawUrl) {
      return null;
    }

    const value = rawUrl.trim();
    if (!value) {
      return null;
    }

    const withProtocol = /^https?:\/\//i.test(value)
      ? value
      : `http://${value}`;
    try {
      const parsed = new URL(withProtocol);
      return parsed.hostname;
    } catch {
      return null;
    }
  }

  private normalizeDomain(raw?: string | null): string | null {
    if (!raw) {
      return null;
    }

    let value = raw.trim().toLowerCase();
    if (!value) {
      return null;
    }

    value = value.replace(/^https?:\/\//, '');
    value = value.replace(/^www\./, '');
    value = value.replace(/^\*\./, '');
    value = value.split(/[/?#:]/)[0] ?? '';
    value = value.replace(/\.+$/, '');

    if (!value || value.length < 3 || value.length > 120) {
      return null;
    }

    if (!/^[a-z0-9.-]+$/.test(value)) {
      return null;
    }

    if (!value.includes('.')) {
      return null;
    }

    if (value.startsWith('-') || value.endsWith('-')) {
      return null;
    }

    return value;
  }

  private readPayloadObject(
    payload: Prisma.JsonValue | null | undefined,
  ): Record<string, unknown> | null {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return null;
    }

    return payload as Record<string, unknown>;
  }

  private readString(
    payload: Record<string, unknown>,
    key: string,
  ): string | null {
    const value = payload[key];
    if (typeof value !== 'string') {
      return null;
    }

    const trimmed = value.trim();
    return trimmed || null;
  }

  private readBool(
    payload: Record<string, unknown>,
    key: string,
    fallback: boolean,
  ): boolean {
    const value = payload[key];
    return typeof value === 'boolean' ? value : fallback;
  }

  private parseLimit(raw: number | undefined): number {
    if (!raw || !Number.isFinite(raw)) {
      return 300;
    }

    return Math.min(1000, Math.max(20, Math.floor(raw)));
  }

  private mapLogItem(item: {
    id: string;
    pcId: string | null;
    payload: Prisma.JsonValue | null;
    createdAt: Date;
    pc: { id: string; name: string; agentId: string } | null;
  }) {
    const payload = this.readPayloadObject(item.payload) ?? {};
    const domain = this.readString(payload, 'domain') ?? '-';
    const url = this.readString(payload, 'url') ?? '-';
    const title = this.readString(payload, 'title') ?? '-';
    const browser = this.readString(payload, 'browser') ?? '-';
    const visitedAt =
      this.readString(payload, 'visitedAt') ?? item.createdAt.toISOString();

    return {
      id: item.id,
      pcId: item.pc?.id ?? item.pcId ?? null,
      pcName: item.pc?.name ?? null,
      agentId: item.pc?.agentId ?? null,
      domain,
      url,
      title,
      browser,
      visitedAt,
      createdAt: item.createdAt.toISOString(),
    };
  }
}
