import {
  BadRequestException,
  Injectable,
  Logger,
  OnModuleDestroy,
  OnModuleInit,
} from '@nestjs/common';
import { Cron, CronExpression } from '@nestjs/schedule';
import { PrismaService } from '../prisma/prisma.service';

export type TelegramSettingsSnapshot = {
  enabled: boolean;
  botToken: string;
  chatId: string;
  dailyReportEnabled: boolean;
  dailyReportTime: string;
  alertHighTopup: boolean;
  highTopupThreshold: number;
  alertServiceOrder: boolean;
  alertSystemError: boolean;
  lastSentAt: string;
  lastError: string;
};

const TG_ENABLED_KEY = 'TELEGRAM_BOT_ENABLED';
const TG_BOT_TOKEN_KEY = 'TELEGRAM_BOT_TOKEN';
const TG_CHAT_ID_KEY = 'TELEGRAM_CHAT_ID';
const TG_DAILY_REPORT_ENABLED_KEY = 'TELEGRAM_DAILY_REPORT_ENABLED';
const TG_DAILY_REPORT_TIME_KEY = 'TELEGRAM_DAILY_REPORT_TIME';
const TG_ALERT_HIGH_TOPUP_KEY = 'TELEGRAM_ALERT_HIGH_TOPUP';
const TG_HIGH_TOPUP_THRESHOLD_KEY = 'TELEGRAM_HIGH_TOPUP_THRESHOLD';
const TG_ALERT_SERVICE_ORDER_KEY = 'TELEGRAM_ALERT_SERVICE_ORDER';
const TG_ALERT_SYSTEM_ERROR_KEY = 'TELEGRAM_ALERT_SYSTEM_ERROR';
const TG_LAST_SENT_AT_KEY = 'TELEGRAM_LAST_SENT_AT';
const TG_LAST_ERROR_KEY = 'TELEGRAM_LAST_ERROR';
const TG_LAST_DAILY_SLOT_KEY = 'TELEGRAM_LAST_DAILY_SLOT';

const DEFAULT_DAILY_TIME = '23:00';
const DEFAULT_HIGH_TOPUP_THRESHOLD = 20000;

export type TelegramAlertKind = 'HIGH_TOPUP' | 'SERVICE_ORDER' | 'SYSTEM_ERROR';

function parseChatIds(raw: string): string[] {
  return (raw ?? '')
    .split(/[,;\s]+/)
    .map((x) => x.trim())
    .filter((x) => x.length > 0);
}

function escapeHtml(text: string): string {
  return (text ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;');
}

export async function sendTelegramAlertIfEnabled(
  prisma: PrismaService,
  kind: TelegramAlertKind,
  messageHtml: string,
): Promise<void> {
  try {
    const rows = await prisma.appSetting.findMany({
      where: {
        key: {
          in: [
            TG_ENABLED_KEY,
            TG_BOT_TOKEN_KEY,
            TG_CHAT_ID_KEY,
            TG_ALERT_HIGH_TOPUP_KEY,
            TG_ALERT_SERVICE_ORDER_KEY,
            TG_ALERT_SYSTEM_ERROR_KEY,
          ],
        },
      },
    });
    const map = new Map(rows.map((r) => [r.key, r.value]));
    if ((map.get(TG_ENABLED_KEY) ?? 'false') !== 'true') return;

    const botToken = (map.get(TG_BOT_TOKEN_KEY) ?? '').trim();
    const chatIds = parseChatIds(map.get(TG_CHAT_ID_KEY) ?? '');
    if (!botToken || chatIds.length === 0) return;

    if (kind === 'HIGH_TOPUP' && (map.get(TG_ALERT_HIGH_TOPUP_KEY) ?? 'true') !== 'true') return;
    if (kind === 'SERVICE_ORDER' && (map.get(TG_ALERT_SERVICE_ORDER_KEY) ?? 'true') !== 'true') return;
    if (kind === 'SYSTEM_ERROR' && (map.get(TG_ALERT_SYSTEM_ERROR_KEY) ?? 'true') !== 'true') return;

    await Promise.allSettled(
      chatIds.map((cid) => postTelegramMessage(botToken, cid, messageHtml)),
    );
  } catch {
    // Fire-and-forget: never block main billing flow
  }
}

async function postTelegramMessage(
  botToken: string,
  chatId: string,
  text: string,
): Promise<void> {
  const url = `https://api.telegram.org/bot${encodeURIComponent(botToken)}/sendMessage`;
  const res = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      chat_id: chatId,
      text,
      parse_mode: 'HTML',
      disable_web_page_preview: true,
    }),
  });

  if (!res.ok) {
    const errText = await res.text().catch(() => '');
    throw new Error(`Telegram API ${res.status}: ${errText.slice(0, 200)}`);
  }
}

@Injectable()
export class SettingsTelegramService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(SettingsTelegramService.name);
  private pollTimer: NodeJS.Timeout | null = null;
  private isPolling = false;
  private lastUpdateId = 0;
  private initializedOffset = false;
  private registeredCommandsForToken = '';

  constructor(private readonly prisma: PrismaService) {}

  onModuleInit(): void {
    this.pollTimer = setInterval(() => {
      void this.pollIncomingCommands();
    }, 3000);
    this.pollTimer.unref?.();
  }

  onModuleDestroy(): void {
    if (this.pollTimer) {
      clearInterval(this.pollTimer);
      this.pollTimer = null;
    }
  }

  async getSettings(): Promise<TelegramSettingsSnapshot> {
    const keys = [
      TG_ENABLED_KEY,
      TG_BOT_TOKEN_KEY,
      TG_CHAT_ID_KEY,
      TG_DAILY_REPORT_ENABLED_KEY,
      TG_DAILY_REPORT_TIME_KEY,
      TG_ALERT_HIGH_TOPUP_KEY,
      TG_HIGH_TOPUP_THRESHOLD_KEY,
      TG_ALERT_SERVICE_ORDER_KEY,
      TG_ALERT_SYSTEM_ERROR_KEY,
      TG_LAST_SENT_AT_KEY,
      TG_LAST_ERROR_KEY,
    ];
    const rows = await this.prisma.appSetting.findMany({
      where: { key: { in: keys } },
    });
    const map = new Map(rows.map((r) => [r.key, r.value]));

    const thresholdRaw = Number(map.get(TG_HIGH_TOPUP_THRESHOLD_KEY) ?? DEFAULT_HIGH_TOPUP_THRESHOLD);
    const highTopupThreshold =
      Number.isFinite(thresholdRaw) && thresholdRaw >= 1000
        ? Math.floor(thresholdRaw)
        : DEFAULT_HIGH_TOPUP_THRESHOLD;

    return {
      enabled: (map.get(TG_ENABLED_KEY) ?? 'false') === 'true',
      botToken: (map.get(TG_BOT_TOKEN_KEY) ?? '').trim(),
      chatId: (map.get(TG_CHAT_ID_KEY) ?? '').trim(),
      dailyReportEnabled: (map.get(TG_DAILY_REPORT_ENABLED_KEY) ?? 'true') === 'true',
      dailyReportTime: this.normalizeTime(map.get(TG_DAILY_REPORT_TIME_KEY) ?? DEFAULT_DAILY_TIME),
      alertHighTopup: (map.get(TG_ALERT_HIGH_TOPUP_KEY) ?? 'true') === 'true',
      highTopupThreshold,
      alertServiceOrder: (map.get(TG_ALERT_SERVICE_ORDER_KEY) ?? 'true') === 'true',
      alertSystemError: (map.get(TG_ALERT_SYSTEM_ERROR_KEY) ?? 'true') === 'true',
      lastSentAt: map.get(TG_LAST_SENT_AT_KEY) ?? '',
      lastError: map.get(TG_LAST_ERROR_KEY) ?? '',
    };
  }

  async updateSettings(payload: Partial<TelegramSettingsSnapshot>): Promise<TelegramSettingsSnapshot> {
    const current = await this.getSettings();
    const enabled = payload.enabled === undefined ? current.enabled : Boolean(payload.enabled);
    const botToken = payload.botToken === undefined ? current.botToken : payload.botToken.trim();
    const chatId = payload.chatId === undefined ? current.chatId : payload.chatId.trim();
    const dailyReportEnabled =
      payload.dailyReportEnabled === undefined
        ? current.dailyReportEnabled
        : Boolean(payload.dailyReportEnabled);
    const dailyReportTime = this.normalizeTime(payload.dailyReportTime ?? current.dailyReportTime);
    const alertHighTopup =
      payload.alertHighTopup === undefined ? current.alertHighTopup : Boolean(payload.alertHighTopup);
    const highTopupThreshold =
      payload.highTopupThreshold !== undefined &&
      Number.isFinite(Number(payload.highTopupThreshold)) &&
      Number(payload.highTopupThreshold) >= 1000
        ? Math.floor(Number(payload.highTopupThreshold))
        : current.highTopupThreshold;
    const alertServiceOrder =
      payload.alertServiceOrder === undefined
        ? current.alertServiceOrder
        : Boolean(payload.alertServiceOrder);
    const alertSystemError =
      payload.alertSystemError === undefined
        ? current.alertSystemError
        : Boolean(payload.alertSystemError);

    await Promise.all([
      this.upsert(TG_ENABLED_KEY, enabled ? 'true' : 'false'),
      this.upsert(TG_BOT_TOKEN_KEY, botToken),
      this.upsert(TG_CHAT_ID_KEY, chatId),
      this.upsert(TG_DAILY_REPORT_ENABLED_KEY, dailyReportEnabled ? 'true' : 'false'),
      this.upsert(TG_DAILY_REPORT_TIME_KEY, dailyReportTime),
      this.upsert(TG_ALERT_HIGH_TOPUP_KEY, alertHighTopup ? 'true' : 'false'),
      this.upsert(TG_HIGH_TOPUP_THRESHOLD_KEY, String(highTopupThreshold)),
      this.upsert(TG_ALERT_SERVICE_ORDER_KEY, alertServiceOrder ? 'true' : 'false'),
      this.upsert(TG_ALERT_SYSTEM_ERROR_KEY, alertSystemError ? 'true' : 'false'),
    ]);

    if (enabled && botToken) {
      void this.registerBotCommands(botToken);
    }

    return this.getSettings();
  }

  async sendTestMessage(override?: { botToken?: string; chatId?: string }) {
    const settings = await this.getSettings();
    const botToken = (override?.botToken ?? settings.botToken).trim();
    const chatIds = parseChatIds(override?.chatId ?? settings.chatId);
    if (!botToken || chatIds.length === 0) {
      throw new BadRequestException('Vui lòng nhập đầy đủ Bot Token và Chat ID trước khi gửi thử.');
    }

    const nowText = new Date().toLocaleString('vi-VN');
    const text =
      `✅ <b>Kết nối Bot Telegram CyberS Admin thành công!</b>\n` +
      `🕒 Thời gian: ${nowText}\n` +
      `🔔 Bạn sẽ nhận được báo cáo chốt ngày và cảnh báo nóng tại đây.\n\n` +
      `💡 Gõ <b>/help</b> để xem danh sách lệnh tra cứu nhanh (doanh thu, máy trạm, hội viên, dịch vụ, cảnh báo).`;

    try {
      for (const cid of chatIds) {
        await postTelegramMessage(botToken, cid, text);
      }
      void this.registerBotCommands(botToken);
      await this.upsert(TG_LAST_SENT_AT_KEY, new Date().toISOString());
      await this.upsert(TG_LAST_ERROR_KEY, '');
      return { ok: true, message: 'Đã gửi tin nhắn kiểm tra tới Telegram thành công!' };
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      await this.upsert(TG_LAST_ERROR_KEY, msg);
      throw new BadRequestException(`Gửi Telegram thất bại: ${msg}`);
    }
  }

  async sendDailyReportNow(override?: { botToken?: string; chatId?: string }) {
    const settings = await this.getSettings();
    const botToken = (override?.botToken ?? settings.botToken).trim();
    const chatIds = parseChatIds(override?.chatId ?? settings.chatId);
    if (!botToken || chatIds.length === 0) {
      throw new BadRequestException('Vui lòng nhập đầy đủ Bot Token và Chat ID.');
    }

    const reportText = await this.buildDailyReportMessage();
    try {
      for (const cid of chatIds) {
        await postTelegramMessage(botToken, cid, reportText);
      }
      await this.upsert(TG_LAST_SENT_AT_KEY, new Date().toISOString());
      await this.upsert(TG_LAST_ERROR_KEY, '');
      return { ok: true, message: 'Đã gửi báo cáo doanh thu hôm nay tới Telegram!' };
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      await this.upsert(TG_LAST_ERROR_KEY, msg);
      throw new BadRequestException(`Gửi báo cáo Telegram thất bại: ${msg}`);
    }
  }

  @Cron(CronExpression.EVERY_MINUTE)
  async runScheduledDailyReportIfDue() {
    try {
      const settings = await this.getSettings();
      const chatIds = parseChatIds(settings.chatId);
      if (!settings.enabled || !settings.dailyReportEnabled || !settings.botToken || chatIds.length === 0) {
        return;
      }

      const now = new Date();
      const [hStr, mStr] = settings.dailyReportTime.split(':');
      if (now.getHours() !== Number(hStr) || now.getMinutes() !== Number(mStr)) {
        return;
      }

      const slotKey = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}:${settings.dailyReportTime}`;
      const lastSlotRow = await this.prisma.appSetting.findUnique({
        where: { key: TG_LAST_DAILY_SLOT_KEY },
      });
      if (lastSlotRow?.value === slotKey) {
        return;
      }

      await this.upsert(TG_LAST_DAILY_SLOT_KEY, slotKey);
      const reportText = await this.buildDailyReportMessage();
      for (const cid of chatIds) {
        await postTelegramMessage(settings.botToken, cid, reportText);
      }
      await this.upsert(TG_LAST_SENT_AT_KEY, now.toISOString());
      await this.upsert(TG_LAST_ERROR_KEY, '');
      this.logger.log(`Đã gửi báo cáo Telegram chốt ngày (${slotKey}).`);
    } catch (error) {
      if (!(await this.prisma.handleTransientConnectionError('TelegramDailyCron', error))) {
        const msg = error instanceof Error ? error.message : String(error);
        this.logger.warn(`Lỗi gửi báo cáo Telegram tự động: ${msg}`);
      }
    }
  }

  // ==================== INTERACTIVE 2-WAY BOT COMMANDS ====================

  private async registerBotCommands(botToken: string): Promise<void> {
    if (!botToken || this.registeredCommandsForToken === botToken) return;
    try {
      const url = `https://api.telegram.org/bot${encodeURIComponent(botToken)}/setMyCommands`;
      const res = await fetch(url, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          commands: [
            { command: 'baocao', description: 'Báo cáo doanh thu hôm nay' },
            { command: 'thang', description: 'Tổng doanh thu tháng này' },
            { command: 'may', description: 'Trạng thái dàn máy đang chơi / trống' },
            { command: 'mon', description: 'Thống kê đồ ăn / dịch vụ hôm nay' },
            { command: 'hoivien', description: 'Tra cứu hội viên (VD: /hoivien SAO)' },
            { command: 'top', description: 'Top 5 hội viên nạp nhiều nhất' },
            { command: 'canhbao', description: 'Xem nhanh cảnh báo bất thường gần đây' },
            { command: 'help', description: 'Xem hướng dẫn tất cả lệnh' },
          ],
        }),
      });
      if (res.ok) {
        this.registeredCommandsForToken = botToken;
      }
    } catch {
      // Non-critical
    }
  }

  private async pollIncomingCommands(): Promise<void> {
    if (this.isPolling) return;
    this.isPolling = true;
    try {
      const settings = await this.getSettings();
      const allowedChatIds = new Set(parseChatIds(settings.chatId));
      if (!settings.enabled || !settings.botToken || allowedChatIds.size === 0) {
        return;
      }

      if (this.registeredCommandsForToken !== settings.botToken) {
        void this.registerBotCommands(settings.botToken);
      }

      const offsetParam = this.lastUpdateId > 0 ? `&offset=${this.lastUpdateId + 1}` : '';
      const url = `https://api.telegram.org/bot${encodeURIComponent(settings.botToken)}/getUpdates?timeout=0&limit=20${offsetParam}`;
      const res = await fetch(url);
      if (!res.ok) return;

      const data = (await res.json()) as {
        ok?: boolean;
        result?: Array<{
          update_id: number;
          message?: {
            chat?: { id?: number | string };
            text?: string;
            date?: number;
          };
        }>;
      };
      if (!data?.ok || !Array.isArray(data.result) || data.result.length === 0) {
        this.initializedOffset = true;
        return;
      }

      // First poll after backend restart: skip old queued messages so we don't spam stale replies
      if (!this.initializedOffset) {
        this.lastUpdateId = data.result[data.result.length - 1].update_id;
        this.initializedOffset = true;
        return;
      }

      for (const update of data.result) {
        if (update.update_id > this.lastUpdateId) {
          this.lastUpdateId = update.update_id;
        }
        const msg = update.message;
        const chatIdStr = msg?.chat?.id !== undefined ? String(msg.chat.id) : '';
        const text = (msg?.text ?? '').trim();
        if (!chatIdStr || !text || !text.startsWith('/')) continue;

        // Security: only respond inside authorized chat(s) / group(s)
        if (!allowedChatIds.has(chatIdStr)) continue;

        const reply = await this.handleTelegramCommand(text);
        if (reply) {
          await postTelegramMessage(settings.botToken, chatIdStr, reply);
        }
      }
    } catch {
      // Ignore transient network errors during polling
    } finally {
      this.isPolling = false;
    }
  }

  private async handleTelegramCommand(rawText: string): Promise<string | null> {
    const parts = rawText.trim().split(/\s+/);
    const rawCmd = (parts[0] ?? '').toLowerCase();
    // Strip @BotUsername suffix in group chats (e.g. /baocao@CyberSNetBot)
    const cmd = rawCmd.includes('@') ? rawCmd.split('@')[0] : rawCmd;
    const arg = parts.slice(1).join(' ').trim();

    switch (cmd) {
      case '/start':
      case '/help':
        return this.buildHelpMessage();
      case '/baocao':
      case '/doanhthu':
        return this.buildDailyReportMessage();
      case '/thang':
        return this.buildMonthlyReportMessage();
      case '/may':
      case '/pcs':
        return this.buildMachinesStatusMessage();
      case '/mon':
      case '/dichvu':
        return this.buildTodayServicesMessage();
      case '/hoivien':
      case '/tim':
        return this.buildMemberLookupMessage(arg);
      case '/top':
        return this.buildTopMembersMessage();
      case '/canhbao':
        return this.buildRecentAlertsMessage();
      default:
        return null;
    }
  }

  private buildHelpMessage(): string {
    return (
      `🤖 <b>TRỢ LÝ PHÒNG MÁY CYBERS ADMIN</b>\n` +
      `━━━━━━━━━━━━━━━━━━━━\n` +
      `📊 <b>/baocao</b> — Doanh thu & tình hình hôm nay\n` +
      `📅 <b>/thang</b> — Tổng doanh thu tháng hiện tại\n` +
      `🖥️ <b>/may</b> — Xem máy nào đang chơi / trống / tắt\n` +
      `🍜 <b>/mon</b> — Thống kê đồ ăn / dịch vụ hôm nay\n` +
      `👤 <b>/hoivien [tên]</b> — Tra cứu số dư hội viên (VD: <code>/hoivien SAO</code>)\n` +
      `🏆 <b>/top</b> — Top 5 hội viên nạp nhiều nhất\n` +
      `🚨 <b>/canhbao</b> — Cảnh báo bất thường & lỗi gần đây`
    );
  }

  private async buildDailyReportMessage(): Promise<string> {
    const now = new Date();
    const startOfDay = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 0, 0, 0, 0);
    const endOfDay = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 23, 59, 59, 999);

    const [topups, closedSessions, serviceOrders, pcs] = await Promise.all([
      this.prisma.memberTransaction.findMany({
        where: {
          type: 'TOPUP',
          createdAt: { gte: startOfDay, lte: endOfDay },
        },
        select: { amountDelta: true },
      }),
      this.prisma.session.findMany({
        where: {
          status: 'CLOSED',
          endedAt: { gte: startOfDay, lte: endOfDay },
        },
        select: { amount: true, durationSeconds: true },
      }),
      this.prisma.pcServiceOrder.findMany({
        where: {
          createdAt: { gte: startOfDay, lte: endOfDay },
        },
        select: { lineTotal: true },
      }),
      this.prisma.pc.findMany({
        select: { status: true },
      }),
    ]);

    const totalTopup = topups.reduce((sum, t) => sum + Math.max(0, Number(t.amountDelta ?? 0)), 0);
    const totalSession = closedSessions.reduce((sum, s) => sum + Math.max(0, Number(s.amount ?? 0)), 0);
    const totalPlayMinutes = Math.round(
      closedSessions.reduce((sum, s) => sum + Math.max(0, Number(s.durationSeconds ?? 0)), 0) / 60,
    );
    const totalService = serviceOrders.reduce((sum, o) => sum + Math.max(0, Number(o.lineTotal ?? 0)), 0);
    const grandTotal = totalTopup + totalSession + totalService;

    const inUseCount = pcs.filter((p) => p.status === 'IN_USE').length;
    const readyCount = pcs.filter((p) => p.status === 'ONLINE' || p.status === 'LOCKED').length;
    const offlineCount = pcs.filter((p) => p.status === 'OFFLINE').length;

    const dateLabel = `${String(now.getDate()).padStart(2, '0')}/${String(now.getMonth() + 1).padStart(2, '0')}/${now.getFullYear()}`;
    const fmt = (n: number) => Math.round(n).toLocaleString('en-US');

    return (
      `📊 <b>BÁO CÁO CHỐT NGÀY — ${dateLabel}</b>\n` +
      `━━━━━━━━━━━━━━━━━━━━\n` +
      `💰 <b>Tổng thu:</b> <b>${fmt(grandTotal)} VND</b>\n` +
      `  • Nạp hội viên (${topups.length} lượt): ${fmt(totalTopup)} VND\n` +
      `  • Giờ chơi thu trực tiếp: ${fmt(totalSession)} VND\n` +
      `  • Dịch vụ / Đồ ăn (${serviceOrders.length} đơn): ${fmt(totalService)} VND\n` +
      `━━━━━━━━━━━━━━━━━━━━\n` +
      `🎮 <b>Phiên chơi đã đóng:</b> ${closedSessions.length} phiên (${totalPlayMinutes} phút)\n` +
      `🖥️ <b>Trạng thái dàn máy:</b> ${inUseCount} đang chơi • ${readyCount} trống • ${offlineCount} tắt\n` +
      `🕒 Cập nhật: ${now.toLocaleTimeString('vi-VN')}`
    );
  }

  private async buildMonthlyReportMessage(): Promise<string> {
    const now = new Date();
    const startOfMonth = new Date(now.getFullYear(), now.getMonth(), 1, 0, 0, 0, 0);

    const [topups, closedSessions, serviceOrders, newMembers] = await Promise.all([
      this.prisma.memberTransaction.findMany({
        where: { type: 'TOPUP', createdAt: { gte: startOfMonth } },
        select: { amountDelta: true },
      }),
      this.prisma.session.findMany({
        where: { status: 'CLOSED', endedAt: { gte: startOfMonth } },
        select: { amount: true, durationSeconds: true },
      }),
      this.prisma.pcServiceOrder.findMany({
        where: { createdAt: { gte: startOfMonth } },
        select: { lineTotal: true },
      }),
      this.prisma.member.count({ where: { createdAt: { gte: startOfMonth } } }),
    ]);

    const totalTopup = topups.reduce((s, t) => s + Math.max(0, Number(t.amountDelta ?? 0)), 0);
    const totalSession = closedSessions.reduce((s, x) => s + Math.max(0, Number(x.amount ?? 0)), 0);
    const totalService = serviceOrders.reduce((s, o) => s + Math.max(0, Number(o.lineTotal ?? 0)), 0);
    const totalHours = Math.round(
      (closedSessions.reduce((s, x) => s + Math.max(0, Number(x.durationSeconds ?? 0)), 0) / 3600) * 10,
    ) / 10;
    const grandTotal = totalTopup + totalSession + totalService;
    const fmt = (n: number) => Math.round(n).toLocaleString('en-US');

    return (
      `📅 <b>DOANH THU THÁNG ${now.getMonth() + 1}/${now.getFullYear()}</b>\n` +
      `━━━━━━━━━━━━━━━━━━━━\n` +
      `💰 <b>Tổng thu tháng:</b> <b>${fmt(grandTotal)} VND</b>\n` +
      `  • Nạp hội viên (${topups.length} lượt): ${fmt(totalTopup)} VND\n` +
      `  • Giờ chơi trực tiếp: ${fmt(totalSession)} VND\n` +
      `  • Dịch vụ / Đồ ăn (${serviceOrders.length} đơn): ${fmt(totalService)} VND\n` +
      `━━━━━━━━━━━━━━━━━━━━\n` +
      `⏱️ Tổng giờ chơi: <b>${totalHours} giờ</b> (${closedSessions.length} phiên)\n` +
      `🆕 Hội viên mới trong tháng: <b>${newMembers}</b>`
    );
  }

  private async buildMachinesStatusMessage(): Promise<string> {
    const pcs = await this.prisma.pc.findMany({
      include: {
        sessions: {
          where: { status: 'ACTIVE' },
          orderBy: { startedAt: 'desc' },
          take: 1,
        },
      },
      orderBy: { name: 'asc' },
    });

    const inUse = pcs.filter((p) => p.status === 'IN_USE');
    const ready = pcs.filter((p) => p.status === 'ONLINE' || p.status === 'LOCKED');
    const offline = pcs.filter((p) => p.status === 'OFFLINE');

    const lines: string[] = [
      `🖥️ <b>TRẠNG THÁI DÀN MÁY (${pcs.length} máy)</b>`,
      `🔵 Đang chơi: <b>${inUse.length}</b> • 🟢 Trống: <b>${ready.length}</b> • ⚫ Tắt: <b>${offline.length}</b>`,
    ];

    if (inUse.length > 0) {
      lines.push(`━━━━━━━━━━━━━━━━━━━━`);
      lines.push(`<b>Các máy đang chơi:</b>`);
      const nowMs = Date.now();
      for (const pc of inUse.slice(0, 25)) {
        const sess = pc.sessions[0];
        const mins = sess ? Math.max(0, Math.floor((nowMs - sess.startedAt.getTime()) / 60_000)) : 0;
        const dur = mins >= 60 ? `${Math.floor(mins / 60)}g${mins % 60}p` : `${mins}p`;
        lines.push(`  • <b>${escapeHtml(pc.name)}</b> — đã chơi ${dur}`);
      }
      if (inUse.length > 25) {
        lines.push(`  ... và ${inUse.length - 25} máy khác`);
      }
    }

    return lines.join('\n');
  }

  private async buildTodayServicesMessage(): Promise<string> {
    const now = new Date();
    const startOfDay = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 0, 0, 0, 0);

    const orders = await this.prisma.pcServiceOrder.findMany({
      where: { createdAt: { gte: startOfDay } },
      include: { serviceItem: { select: { name: true } } },
    });

    if (orders.length === 0) {
      return `🍜 <b>Dịch vụ hôm nay:</b> Chưa có đơn đồ ăn / nước uống nào.`;
    }

    const byItem = new Map<string, { qty: number; total: number }>();
    let grandTotal = 0;
    for (const o of orders) {
      const name = o.serviceItem?.name ?? 'Món khác';
      const cur = byItem.get(name) ?? { qty: 0, total: 0 };
      cur.qty += Math.max(1, o.quantity);
      cur.total += Number(o.lineTotal ?? 0);
      grandTotal += Number(o.lineTotal ?? 0);
      byItem.set(name, cur);
    }

    const topItems = Array.from(byItem.entries())
      .sort((a, b) => b[1].total - a[1].total)
      .slice(0, 10);

    const lines = [
      `🍜 <b>DỊCH VỤ / ĐỒ ĂN HÔM NAY</b>`,
      `💰 Tổng: <b>${Math.round(grandTotal).toLocaleString('en-US')} VND</b> (${orders.length} đơn)`,
      `━━━━━━━━━━━━━━━━━━━━`,
      ...topItems.map(
        ([name, v]) => `  • ${escapeHtml(name)}: <b>x${v.qty}</b> (${Math.round(v.total).toLocaleString('en-US')}đ)`,
      ),
    ];

    return lines.join('\n');
  }

  private async buildMemberLookupMessage(keyword: string): Promise<string> {
    if (!keyword) {
      return `👤 Vui lòng nhập tên hội viên cần tra cứu.\nVí dụ: <code>/hoivien SAO</code>`;
    }

    const members = await this.prisma.member.findMany({
      where: {
        OR: [
          { username: { contains: keyword, mode: 'insensitive' } },
          { fullName: { contains: keyword, mode: 'insensitive' } },
          { phone: { contains: keyword, mode: 'insensitive' } },
        ],
      },
      take: 5,
      orderBy: { updatedAt: 'desc' },
    });

    if (members.length === 0) {
      return `❌ Không tìm thấy hội viên nào khớp với "<b>${escapeHtml(keyword)}</b>".`;
    }

    const fmt = (n: number) => Math.round(n).toLocaleString('en-US');
    const blocks = members.map(
      (m) =>
        `👤 <b>${escapeHtml(m.username)}</b> (${escapeHtml(m.fullName)}) [${m.memberType}]\n` +
        `  • Số dư: <b>${fmt(Number(m.balance))}đ</b> | KM: ${fmt(Number(m.promoBalance))}đ\n` +
        `  • Tổng nạp: ${fmt(Number(m.totalTopup))}đ | Trạng thái: ${m.isActive ? '✅ Hoạt động' : '⛔ Khóa'}`,
    );

    return `🔎 <b>KẾT QUẢ TRA CỨU (${members.length})</b>\n━━━━━━━━━━━━━━━━━━━━\n${blocks.join('\n\n')}`;
  }

  private async buildTopMembersMessage(): Promise<string> {
    const members = await this.prisma.member.findMany({
      where: { totalTopup: { gt: 0 } },
      orderBy: { totalTopup: 'desc' },
      take: 5,
      select: { username: true, fullName: true, totalTopup: true, balance: true },
    });

    if (members.length === 0) {
      return `🏆 Chưa có dữ liệu tổng nạp hội viên.`;
    }

    const fmt = (n: number) => Math.round(n).toLocaleString('en-US');
    const lines = [
      `🏆 <b>TOP 5 HỘI VIÊN NẠP NHIỀU NHẤT</b>`,
      `━━━━━━━━━━━━━━━━━━━━`,
      ...members.map(
        (m, idx) =>
          `${idx + 1}. <b>${escapeHtml(m.username)}</b> — Tổng nạp: <b>${fmt(Number(m.totalTopup))}đ</b> (Dư: ${fmt(Number(m.balance))}đ)`,
      ),
    ];
    return lines.join('\n');
  }

  private async buildRecentAlertsMessage(): Promise<string> {
    const since = new Date(Date.now() - 24 * 60 * 60 * 1000);
    const [highTopups, errorEvents] = await Promise.all([
      this.prisma.memberTransaction.findMany({
        where: {
          type: 'TOPUP',
          amountDelta: { gte: 20000 },
          createdAt: { gte: since },
        },
        include: { member: { select: { username: true } } },
        orderBy: { createdAt: 'desc' },
        take: 5,
      }),
      this.prisma.eventLog.findMany({
        where: {
          createdAt: { gte: since },
          eventType: {
            in: ['security.attack', 'server.error', 'server.app.error', 'backup.failed', 'backup.restored'],
          },
        },
        orderBy: { createdAt: 'desc' },
        take: 5,
      }),
    ]);

    const lines = [`🚨 <b>CẢNH BÁO 24 GIỜ QUA</b>`, `━━━━━━━━━━━━━━━━━━━━`];
    if (errorEvents.length === 0 && highTopups.length === 0) {
      lines.push(`✅ Hệ thống ổn định, không có cảnh báo bất thường nào.`);
      return lines.join('\n');
    }

    for (const ev of errorEvents) {
      const t = ev.createdAt.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' });
      lines.push(`🔴 [${t}] <b>${escapeHtml(ev.eventType)}</b>`);
    }
    for (const tx of highTopups) {
      const t = tx.createdAt.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' });
      lines.push(
        `🟠 [${t}] Nạp cao <b>+${Math.round(Number(tx.amountDelta)).toLocaleString('en-US')}đ</b> — ${escapeHtml(tx.member?.username ?? 'Hội viên')}`,
      );
    }

    return lines.join('\n');
  }

  private normalizeTime(value: string): string {
    const raw = (value ?? '').trim();
    return /^([01]\d|2[0-3]):([0-5]\d)$/.test(raw) ? raw : DEFAULT_DAILY_TIME;
  }

  private async upsert(key: string, value: string): Promise<void> {
    await this.prisma.appSetting.upsert({
      where: { key },
      update: { value },
      create: { key, value },
    });
  }
}
