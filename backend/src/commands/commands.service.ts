import { BadRequestException, Injectable, NotFoundException } from '@nestjs/common';
import {
  CommandStatus,
  CommandType,
  EventSource,
  MemberTransactionType,
  Pc,
  PcStatus,
  Prisma,
} from '@prisma/client';
import { Cron, CronExpression } from '@nestjs/schedule';
import { ConfigService } from '@nestjs/config';
import { randomUUID } from 'crypto';
import * as dgram from 'dgram';
import * as os from 'os';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';
import { PcsService } from '../pcs/pcs.service';
import { CommandAckPayload } from './types/command-ack.type';
import { UploadPcScreenshotDto } from './dto/upload-pc-screenshot.dto';
import { UploadPcLiveFrameDto } from './dto/upload-pc-live-frame.dto';
import { RemoteInputDto } from './dto/remote-input.dto';
import { ReportCleanRamResultDto } from './dto/report-clean-ram-result.dto';
import {
  calculateSessionAmountByPromotions,
} from '../pricing/time-based-billing.util';

const UUID_REGEX = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
type CommandRequestedBy = string | undefined;
const ADMIN_LOGIN_MARKER = '|admin-login';

type LiveFrameStoreItem = {
  pcId: string;
  requestId: string | null;
  imageBase64: string;
  mimeType: string;
  width: number | null;
  height: number | null;
  capturedAt: string;
  uploadedAt: string;
  activeAppName?: string | null;
  activeWindowTitle?: string | null;
};

@Injectable()
export class CommandsService {
  constructor(
    private readonly prisma: PrismaService,
    private readonly realtime: RealtimeService,
    private readonly configService: ConfigService,
  ) { }

  private readonly runningAppsStore = new Map<string, Array<{ pid: number; name: string; title: string }>>();
  private readonly liveFrameStore = new Map<string, LiveFrameStoreItem>();
  private readonly liveFrameByPcId = new Map<string, LiveFrameStoreItem>();
  private readonly maxLiveFramesPerPc = 10;

  private async findPcById(pcId: string): Promise<Pc | null> {
    if (!pcId || !UUID_REGEX.test(pcId.trim())) {
      return null;
    }
    return this.prisma.pc.findUnique({ where: { id: pcId.trim() } });
  }

  async requestRunningApps(pcId: string, requestedBy?: string) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const sockets = this.realtime.countAgentSockets(pc.agentId);
    if (sockets <= 0) {
      return { ok: false, reason: 'AGENT_OFFLINE' };
    }

    const requestId = randomUUID();
    const payload = {
      pcId: pc.id,
      agentId: pc.agentId,
      requestId,
      requestedBy: requestedBy || 'admin.desktop',
      requestedAt: new Date().toISOString(),
    };

    this.realtime.emitToAgent(pc.agentId, 'admin.get_running_apps', payload);
    return { ok: true, requestId };
  }

  async uploadRunningApps(pcId: string, body: { requestId: string; apps: Array<{ pid: number; name: string; title: string }> }) {
    this.runningAppsStore.set(body.requestId, body.apps || []);
    return { ok: true };
  }

  async getLatestRunningApps(pcId: string, requestId?: string) {
    if (!requestId) {
      return { ok: false, reason: 'MISSING_REQUEST_ID' };
    }

    const apps = this.runningAppsStore.get(requestId);
    if (!apps) {
      return { ok: false, reason: 'PENDING' };
    }

    return { ok: true, apps };
  }

  async killProcess(pcId: string, body: { pid: number; name: string }) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    this.realtime.emitToAgent(pc.agentId, 'admin.kill_process', {
      pcId: pc.id,
      pid: body.pid,
      name: body.name,
    });

    return { ok: true };
  }

  async requestPcCleanRam(pcId: string, requestedBy?: string) {
    const ramCleanerSetting = await this.prisma.appSetting.findUnique({
      where: { key: 'client_ram_cleaner_enabled' },
    });
    if ((ramCleanerSetting?.value ?? '').trim().toLowerCase() === 'false') {
      return { ok: false, reason: 'FEATURE_DISABLED' as const };
    }

    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    if (this.realtime.countAgentSockets(pc.agentId) <= 0) {
      return { ok: false, reason: 'AGENT_OFFLINE' as const };
    }

    const requestId = randomUUID();
    const normalizedRequestedBy = requestedBy?.trim() || 'admin.desktop';
    const sentAt = new Date().toISOString();

    this.realtime.emitToAgent(pc.agentId, 'command.clean_ram', {
      requestId,
      pcId: pc.id,
      requestedBy: normalizedRequestedBy,
      sentAt,
    });

    await this.logEvent(EventSource.ADMIN, 'pc.ram.clean.requested', pc.id, {
      requestId,
      requestedBy: normalizedRequestedBy,
    });

    return { ok: true, requestId, pcId: pc.id };
  }

  async reportPcCleanRamResult(pcId: string, body: ReportCleanRamResultDto) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }
    return this.handlePcCleanRamResult(pc, body);
  }

  async reportPcCleanRamResultByAgent(agentId: string, body: ReportCleanRamResultDto) {
    const trimmedAgentId = agentId?.trim();
    if (!trimmedAgentId) {
      throw new BadRequestException('agentId is required');
    }

    const pc = await this.prisma.pc.findFirst({
      where: {
        agentId: {
          equals: trimmedAgentId,
          mode: 'insensitive',
        },
      },
    });
    if (!pc) {
      throw new NotFoundException('PC not found');
    }
    return this.handlePcCleanRamResult(pc, body);
  }

  private async handlePcCleanRamResult(pc: Pc, body: ReportCleanRamResultDto) {
    const source = (body.source?.trim() || 'admin').toLowerCase();
    const requestId = body.requestId?.trim() || null;
    const freedMb = Math.max(0, Math.round(body.freedMb));
    const totalMb = Math.max(0, Math.round(body.totalMb));
    const availableMb = Math.max(0, Math.round(body.availableMb));
    const usedPercentBefore = Math.min(100, Math.max(0, Math.round(body.usedPercentBefore)));
    const usedPercentAfter = Math.min(100, Math.max(0, Math.round(body.usedPercentAfter)));
    const trimmedProcesses = Math.max(0, Math.round(body.trimmedProcesses ?? 0));
    const at = new Date().toISOString();

    if (source === 'admin' || source === 'client') {
      await this.logEvent(EventSource.CLIENT, 'pc.ram.cleaned', pc.id, {
        requestId,
        source,
        freedMb,
        totalMb,
        availableMb,
        usedPercentBefore,
        usedPercentAfter,
        trimmedProcesses,
        at,
      });
    }

    if (source !== 'auto_lock') {
      this.realtime.emitToAll('pc.ram.cleaned', {
        pcId: pc.id,
        pcName: pc.name,
        agentId: pc.agentId,
        requestId,
        source,
        freedMb,
        totalMb,
        availableMb,
        usedPercentBefore,
        usedPercentAfter,
        trimmedProcesses,
        at,
      });
    }

    return { ok: true };
  }

  async createOpenCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    return this.createAndDispatch(pcId, CommandType.OPEN, requestedBy);
  }

  async createAdminLoginCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    const requestedByWithMarker = this.appendAdminLoginMarker(requestedBy);
    return this.createAndDispatch(pcId, CommandType.OPEN, requestedByWithMarker);
  }

  async createGuestOpenCommand(
    pcId: string,
    amount: number,
    requestedBy?: CommandRequestedBy,
  ) {
    const normalizedAmount = this.roundMoney(amount);
    const command = await this.createAndDispatch(pcId, CommandType.OPEN, requestedBy);

    if (
      command.status !== CommandStatus.PENDING &&
      command.status !== CommandStatus.SENT &&
      command.status !== CommandStatus.ACK_SUCCESS
    ) {
      return command;
    }

    await this.logEvent(EventSource.ADMIN, 'guest.pc.presence', command.pcId, {
      isActive: true,
      displayName: 'Khách vãng lai',
      prepaidAmount: normalizedAmount,
      requestedBy: requestedBy?.trim() || 'admin.desktop',
      at: new Date().toISOString(),
    });

    // Emit prepaid amount to the client agent so it can compute the correct session time
    const hourlyRate = await this.resolveHourlyRateForPc(command.pcId);
    const targetPc = await this.prisma.pc.findUnique({ where: { id: command.pcId } });
    if (targetPc) {
      this.realtime.emitToAgent(targetPc.agentId, 'guest.prepaid.configure', {
        pcId: command.pcId,
        prepaidAmount: normalizedAmount,
        hourlyRate,
        issuedAt: new Date().toISOString(),
      });
    }

    return command;
  }

  async configureGuestPrepaid(
    pcId: string,
    amount: number,
    requestedBy?: CommandRequestedBy,
  ) {
    const targetPc = await this.prisma.pc.findUnique({
      where: { id: pcId },
      include: {
        sessions: {
          where: { status: 'ACTIVE' },
          orderBy: { startedAt: 'desc' },
          take: 1,
        },
      },
    });
    if (!targetPc) {
      throw new NotFoundException('PC not found');
    }

    if (!Number.isFinite(amount) || amount === 0) {
      throw new BadRequestException('Số tiền khách vãng lai không hợp lệ');
    }
    const normalizedAmount = Math.round(amount * 100) / 100;

    const latestPresence = await this.prisma.eventLog.findFirst({
      where: {
        pcId: targetPc.id,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
    });

    const parsedLatest =
      latestPresence &&
        latestPresence.eventType === 'guest.pc.presence' &&
        this.isActivePresencePayload(latestPresence.payload)
        ? (latestPresence.payload as Record<string, unknown>)
        : null;
    const currentPrepaid = parsedLatest ? Number(parsedLatest.prepaidAmount || 0) : 0;
    const totalPrepaid = currentPrepaid + normalizedAmount;
    if (totalPrepaid < 0) {
      throw new BadRequestException(
        `Số tiền trừ (${Math.abs(normalizedAmount).toLocaleString('vi-VN')} VND) vượt quá số tiền trả trước hiện có (${currentPrepaid.toLocaleString('vi-VN')} VND)`,
      );
    }

    await this.logEvent(EventSource.ADMIN, 'guest.pc.presence', targetPc.id, {
      isActive: true,
      displayName: (typeof parsedLatest?.displayName === 'string' && parsedLatest.displayName) || 'Khách vãng lai',
      prepaidAmount: totalPrepaid,
      requestedBy: requestedBy?.trim() || 'admin.desktop',
      at: new Date().toISOString(),
    });

    const eventName = normalizedAmount >= 0 ? 'guest.prepaid.converted' : 'guest.prepaid.deducted';
    await this.logEvent(EventSource.ADMIN, eventName, targetPc.id, {
      pcName: targetPc.name,
      amount: normalizedAmount,
      totalPrepaid,
      requestedBy: requestedBy?.trim() || 'admin.desktop',
      at: new Date().toISOString(),
    });

    const hourlyRate = await this.resolveHourlyRateForPc(targetPc.id);
    this.realtime.emitToAgent(targetPc.agentId, 'guest.prepaid.configure', {
      pcId: targetPc.id,
      prepaidAmount: totalPrepaid,
      hourlyRate,
      issuedAt: new Date().toISOString(),
    });

    this.realtime.emitToAll('pc.status.changed', {
      pcId: targetPc.id,
      agentId: targetPc.agentId,
      status: targetPc.status,
    });
    this.realtime.emitToAll('finance.changed', {
      reason: eventName,
      pcId: targetPc.id,
      amount: normalizedAmount,
    });

    return {
      ok: true,
      pcId: targetPc.id,
      prepaidAmount: totalPrepaid,
      hourlyRate,
    };
  }

  async createLockCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    return this.createAndDispatch(pcId, CommandType.LOCK, requestedBy);
  }

  async createRestartCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    return this.createAndDispatch(pcId, CommandType.RESTART, requestedBy);
  }

  async createShutdownCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    return this.createAndDispatch(pcId, CommandType.SHUTDOWN, requestedBy);
  }

  async wakePc(
    pcId: string,
    macAddressRaw?: string,
    broadcastAddressRaw?: string,
    requestedBy?: CommandRequestedBy,
  ) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const effectiveMacRaw =
      macAddressRaw?.trim() ||
      PcsService.macAddressByAgentId.get(pc.agentId.toUpperCase()) ||
      '';
    const normalizedMacHex = this.normalizeMacAddress(effectiveMacRaw);
    if (!normalizedMacHex) {
      throw new BadRequestException('MAC address is invalid');
    }

    const broadcastAddress = this.resolveWakeBroadcastAddress(
      broadcastAddressRaw,
      pc.ipAddress,
    );

    const packet = this.buildWakeMagicPacket(normalizedMacHex);
    await this.sendWakePacket(packet, broadcastAddress, 9);

    const formattedMac = this.formatMacAddress(normalizedMacHex);
    await PcsService.rememberMacAddress(this.prisma, pc.agentId, formattedMac);
    PcsService.wakingPcIds.set(pc.id, Date.now());

    this.realtime.emitToAll('pc.status.changed', {
      pcId: pc.id,
      agentId: pc.agentId,
      previousStatus: pc.status,
      status: 'BOOTING',
      at: new Date().toISOString(),
      sourceEvent: 'command.wake',
    });

    await this.logEvent(EventSource.ADMIN, 'pc.wake.sent', pc.id, {
      macAddress: formattedMac,
      broadcastAddress,
      requestedBy: requestedBy?.trim() || 'admin.desktop',
      sentAt: new Date().toISOString(),
    });

    return {
      ok: true,
      pcId: pc.id,
      macAddress: formattedMac,
      broadcastAddress,
    };
  }

  async createCloseAppsCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    return this.createAndDispatch(pcId, CommandType.CLOSE_APPS, requestedBy);
  }

  async createPauseCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    return this.createAndDispatch(pcId, CommandType.PAUSE, requestedBy);
  }

  async createResumeCommand(pcId: string, requestedBy?: CommandRequestedBy) {
    return this.createAndDispatch(pcId, CommandType.RESUME, requestedBy);
  }

  async notifyPc(pcId: string, message: string, requestedBy?: CommandRequestedBy) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const trimmed = message.trim();
    if (!trimmed) {
      return { ok: false, reason: 'EMPTY_MESSAGE' as const };
    }

    const sockets = this.realtime.countAgentSockets(pc.agentId);
    if (sockets <= 0) {
      return { ok: false, reason: 'AGENT_OFFLINE' as const };
    }

    const payload = {
      message: trimmed,
      requestedBy: requestedBy?.trim() || 'admin.desktop',
      sentAt: new Date().toISOString(),
    };

    this.realtime.emitToAgent(pc.agentId, 'admin.notify', payload);
    await this.logEvent(EventSource.ADMIN, 'admin.notify.sent', pc.id, payload);
    return { ok: true };
  }

  async requestPcScreenshot(pcId: string, requestedBy?: CommandRequestedBy) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const sockets = this.realtime.countAgentSockets(pc.agentId);
    if (sockets <= 0) {
      return { ok: false, reason: 'AGENT_OFFLINE' as const };
    }

    const requestId = randomUUID();
    const payload = {
      pcId: pc.id,
      agentId: pc.agentId,
      requestId,
      requestedBy: requestedBy?.trim() || 'admin.desktop',
      requestedAt: new Date().toISOString(),
    };

    this.realtime.emitToAgent(pc.agentId, 'admin.capture_screenshot', payload);
    await this.logEvent(EventSource.ADMIN, 'pc.screenshot.requested', pc.id, payload);

    return {
      ok: true,
      requestId,
      sentAt: new Date().toISOString(),
    };
  }

  async uploadPcScreenshot(pcId: string, body: UploadPcScreenshotDto) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const normalizedAgentId = body.agentId.trim();
    if (!normalizedAgentId) {
      throw new BadRequestException('agentId is required');
    }

    if (!pc.agentId) {
      throw new BadRequestException('AGENT_MISMATCH');
    }
    if (
      normalizedAgentId.localeCompare(pc.agentId, undefined, {
        sensitivity: 'accent',
      }) !== 0
    ) {
      throw new BadRequestException('AGENT_MISMATCH');
    }

    const imageBase64 = this.normalizeBase64(body.imageBase64);
    if (!imageBase64) {
      throw new BadRequestException('Invalid imageBase64');
    }

    if (imageBase64.length > 6_000_000) {
      throw new BadRequestException('Screenshot too large');
    }

    const payload = {
      requestId: body.requestId?.trim() || null,
      imageBase64,
      mimeType: body.mimeType?.trim() || 'image/jpeg',
      width: body.width ?? null,
      height: body.height ?? null,
      capturedAt: body.capturedAt ?? new Date().toISOString(),
      uploadedAt: new Date().toISOString(),
    };

    const created = await this.prisma.eventLog.create({
      data: {
        source: EventSource.CLIENT,
        eventType: 'pc.screenshot.captured',
        pcId: pc.id,
        payload,
      },
    });

    return {
      ok: true,
      screenshotEventId: created.id,
      capturedAt: payload.capturedAt,
      serverTime: new Date().toISOString(),
    };
  }

  async getLatestPcScreenshot(pcId: string, requestId?: string) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const events = await this.prisma.eventLog.findMany({
      where: {
        pcId: pc.id,
        eventType: 'pc.screenshot.captured',
      },
      orderBy: { createdAt: 'desc' },
      take: 20,
    });

    const normalizedRequestId = requestId?.trim();
    const picked = events.find((item) => {
      if (!normalizedRequestId) {
        return true;
      }

      const payload = this.parseScreenshotPayload(item.payload);
      if (!payload) {
        return false;
      }

      return payload.requestId === normalizedRequestId;
    });

    if (!picked) {
      return {
        ok: false,
        reason: 'NOT_FOUND' as const,
        serverTime: new Date().toISOString(),
      };
    }

    const payload = this.parseScreenshotPayload(picked.payload);
    if (!payload) {
      return {
        ok: false,
        reason: 'INVALID_PAYLOAD' as const,
        serverTime: new Date().toISOString(),
      };
    }

    return {
      ok: true,
      screenshot: {
        eventId: picked.id,
        requestId: payload.requestId,
        imageBase64: payload.imageBase64,
        mimeType: payload.mimeType ?? 'image/jpeg',
        width: payload.width,
        height: payload.height,
        capturedAt: payload.capturedAt ?? picked.createdAt.toISOString(),
        createdAt: picked.createdAt.toISOString(),
      },
      serverTime: new Date().toISOString(),
    };
  }

  async requestPcLiveFrame(
    pcId: string,
    requestedBy?: CommandRequestedBy,
    options?: { maxWidth?: number; jpegQuality?: number },
  ) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const sockets = this.realtime.countAgentSockets(pc.agentId);
    if (sockets <= 0) {
      return { ok: false, reason: 'AGENT_OFFLINE' as const };
    }

    const requestId = randomUUID();
    const payload: {
      pcId: string;
      agentId: string;
      requestId: string;
      requestedBy: string;
      requestedAt: string;
      maxWidth?: number;
      jpegQuality?: number;
    } = {
      pcId: pc.id,
      agentId: pc.agentId,
      requestId,
      requestedBy: requestedBy?.trim() || 'admin.desktop',
      requestedAt: new Date().toISOString(),
    };

    if (typeof options?.maxWidth === 'number' && Number.isFinite(options.maxWidth)) {
      payload.maxWidth = Math.min(1920, Math.max(160, Math.round(options.maxWidth)));
    }
    if (typeof options?.jpegQuality === 'number' && Number.isFinite(options.jpegQuality)) {
      payload.jpegQuality = Math.min(95, Math.max(15, Math.round(options.jpegQuality)));
    }

    this.realtime.emitToAgent(pc.agentId, 'admin.live_frame.request', payload);
    return {
      ok: true,
      requestId,
      sentAt: new Date().toISOString(),
    };
  }

  async uploadPcLiveFrame(pcId: string, body: UploadPcLiveFrameDto) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const normalizedAgentId = body.agentId.trim();
    if (!normalizedAgentId) {
      throw new BadRequestException('agentId is required');
    }

    if (!pc.agentId) {
      throw new BadRequestException('AGENT_MISMATCH');
    }
    if (
      normalizedAgentId.localeCompare(pc.agentId, undefined, {
        sensitivity: 'accent',
      }) !== 0
    ) {
      throw new BadRequestException('AGENT_MISMATCH');
    }

    const imageBase64 = this.normalizeBase64(body.imageBase64);
    if (!imageBase64) {
      throw new BadRequestException('Invalid imageBase64');
    }

    if (imageBase64.length > 6_000_000) {
      throw new BadRequestException('Live frame too large');
    }

    const payload: LiveFrameStoreItem = {
      pcId: pc.id,
      requestId: body.requestId?.trim() || null,
      imageBase64,
      mimeType: body.mimeType?.trim() || 'image/jpeg',
      width: body.width ?? null,
      height: body.height ?? null,
      capturedAt: body.capturedAt ?? new Date().toISOString(),
      uploadedAt: new Date().toISOString(),
      activeAppName: body.activeAppName?.trim() || null,
      activeWindowTitle: body.activeWindowTitle?.trim() || null,
    };

    if (payload.requestId) {
      this.liveFrameStore.set(payload.requestId, payload);

      const pcRequestIds: string[] = [];
      for (const [requestId, frame] of this.liveFrameStore) {
        if (frame.pcId === pc.id) {
          pcRequestIds.push(requestId);
        }
      }

      while (pcRequestIds.length > this.maxLiveFramesPerPc) {
        const oldestRequestId = pcRequestIds.shift();
        if (!oldestRequestId) {
          break;
        }
        this.liveFrameStore.delete(oldestRequestId);
      }
    }
    this.liveFrameByPcId.set(pc.id, payload);

    return {
      ok: true,
      requestId: payload.requestId,
      capturedAt: payload.capturedAt,
      serverTime: new Date().toISOString(),
    };
  }

  async getLatestPcLiveFrame(pcId: string, requestId?: string) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const normalizedRequestId = requestId?.trim();
    const frame = normalizedRequestId
      ? this.liveFrameStore.get(normalizedRequestId)
      : this.liveFrameByPcId.get(pc.id);

    if (!frame) {
      return {
        ok: false,
        reason: 'PENDING' as const,
        serverTime: new Date().toISOString(),
      };
    }

    return {
      ok: true,
      frame: {
        requestId: frame.requestId,
        imageBase64: frame.imageBase64,
        mimeType: frame.mimeType,
        width: frame.width,
        height: frame.height,
        capturedAt: frame.capturedAt,
        uploadedAt: frame.uploadedAt,
        activeAppName: frame.activeAppName ?? null,
        activeWindowTitle: frame.activeWindowTitle ?? null,
      },
      serverTime: new Date().toISOString(),
    };
  }

  async sendRemoteInput(pcId: string, body: RemoteInputDto) {
    const pc = await this.findPcById(pcId);
    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const sockets = this.realtime.countAgentSockets(pc.agentId);
    if (sockets <= 0) {
      return { ok: false, reason: 'AGENT_OFFLINE' as const };
    }

    const type = (body.type ?? '').trim().toLowerCase();
    const allowedTypes = new Set([
      'mouse_move',
      'mouse_down',
      'mouse_up',
      'mouse_wheel',
      'key_down',
      'key_up',
      'text',
    ]);
    if (!allowedTypes.has(type)) {
      throw new BadRequestException('Invalid remote input type');
    }

    const payload = {
      pcId: pc.id,
      agentId: pc.agentId,
      type,
      x: this.normalizeCoordinate(body.x),
      y: this.normalizeCoordinate(body.y),
      button: body.button?.trim().toLowerCase() ?? null,
      delta: Number.isFinite(body.delta) ? Math.round(body.delta as number) : null,
      key: body.key?.trim() ?? null,
      text: body.text ?? null,
      modifiers: Array.isArray(body.modifiers) ? body.modifiers.slice(0, 6) : [],
      issuedAt: new Date().toISOString(),
    };

    this.realtime.emitToAgent(pc.agentId, 'admin.remote_input', payload);
    return { ok: true, at: payload.issuedAt };
  }

  async getCommandById(commandId: string) {
    const command = await this.prisma.command.findUnique({
      where: { id: commandId },
      include: {
        pc: true,
      },
    });

    if (!command) {
      throw new NotFoundException('Command not found');
    }

    return command;
  }

  async acknowledgeFromAgent(payload: CommandAckPayload) {
    const command = await this.prisma.command.findUnique({
      where: { id: payload.commandId },
      include: { pc: true },
    });

    if (!command) {
      await this.logEvent(EventSource.SERVER, 'command.ack.not_found', undefined, payload);
      return { ok: false, reason: 'COMMAND_NOT_FOUND' as const };
    }

    if (command.pc.agentId !== payload.agentId) {
      await this.logEvent(EventSource.SERVER, 'command.ack.agent_mismatch', command.pcId, {
        commandId: command.id,
        expectedAgentId: command.pc.agentId,
        actualAgentId: payload.agentId,
      });
      return { ok: false, reason: 'AGENT_MISMATCH' as const };
    }

    if (
      command.status === CommandStatus.ACK_SUCCESS ||
      command.status === CommandStatus.ACK_FAILED ||
      command.status === CommandStatus.TIMEOUT
    ) {
      return { ok: true, command };
    }

    const nextStatus =
      payload.result === 'SUCCESS'
        ? CommandStatus.ACK_SUCCESS
        : CommandStatus.ACK_FAILED;
    const errorMessage =
      payload.result === 'SUCCESS'
        ? null
        : payload.message?.trim() || 'Client returned failed';

    const result = await this.prisma.$transaction(async (tx) => {
      const updatedCommand = await tx.command.update({
        where: { id: command.id },
        data: {
          status: nextStatus,
          ackAt: new Date(),
          errorMessage,
        },
        include: { pc: true },
      });

      let statusTransition:
        | { pcId: string; agentId: string; previousStatus: PcStatus; status: PcStatus }
        | null = null;
      let sessionEvent:
        | {
          type: 'session.opened' | 'session.closed';
          sessionId: string;
          amount?: number;
          billableMinutes?: number;
          hourlyRate?: number;
        }
        | null = null;
      let adminLoginActivated = false;
      let preserveSessionForRestart = false;

      if (payload.result === 'SUCCESS') {
        const existingPc = await tx.pc.findUnique({ where: { id: command.pcId } });
        const isAdminLoginOpen =
          command.type === CommandType.OPEN &&
          this.hasAdminLoginMarker(command.requestedBy);
        const targetStatus =
          command.type === CommandType.OPEN
            ? PcStatus.IN_USE
            : command.type === CommandType.LOCK
              ? PcStatus.ONLINE
              : command.type === CommandType.SHUTDOWN ||
                command.type === CommandType.RESTART
                ? PcStatus.OFFLINE
                : command.type === CommandType.PAUSE
                  ? PcStatus.PAUSED
                  : command.type === CommandType.RESUME
                    ? PcStatus.IN_USE
                    : existingPc?.status ?? PcStatus.ONLINE;

        if (existingPc && existingPc.status !== targetStatus) {
          const updatedPc = await tx.pc.update({
            where: { id: existingPc.id },
            data: { status: targetStatus },
          });

          statusTransition = {
            pcId: updatedPc.id,
            agentId: updatedPc.agentId,
            previousStatus: existingPc.status,
            status: updatedPc.status,
          };
        }

        if (command.type === CommandType.OPEN && !isAdminLoginOpen) {
          const activeSession = await tx.session.findFirst({
            where: {
              pcId: command.pcId,
              status: 'ACTIVE',
            },
          });

          if (!activeSession) {
            const hourlyRate = await this.resolveHourlyRateForPcTx(tx, command.pcId);
            const pricePerMinute = this.toPricePerMinute(hourlyRate);

            const createdSession = await tx.session.create({
              data: {
                pcId: command.pcId,
                startedAt: new Date(),
                status: 'ACTIVE',
                pricePerMinute,
              },
            });
            await tx.supportMessage.deleteMany({
              where: { pcId: command.pcId },
            });
            sessionEvent = {
              type: 'session.opened',
              sessionId: createdSession.id,
              hourlyRate,
            };
          }
        }

        if (isAdminLoginOpen) {
          await tx.eventLog.create({
            data: {
              source: EventSource.ADMIN,
              eventType: 'admin.pc.presence',
              pcId: command.pcId,
              payload: {
                isActive: true,
                username: 'Admin',
                fullName: 'Admin',
                requestedBy: command.requestedBy,
                at: new Date().toISOString(),
              },
            },
          });
          adminLoginActivated = true;
        }

        if (
          command.type === CommandType.LOCK ||
          command.type === CommandType.SHUTDOWN ||
          command.type === CommandType.RESTART
        ) {
          preserveSessionForRestart =
            command.type === CommandType.RESTART
              ? await this.shouldPreserveSessionForRestartTx(tx, command.pcId)
              : false;
          const shouldCloseSession =
            command.type === CommandType.LOCK ||
            command.type === CommandType.SHUTDOWN ||
            (command.type === CommandType.RESTART && !preserveSessionForRestart);

          if (shouldCloseSession) {
            const applySettlementRules = command.type !== CommandType.RESTART;
            const closedSession = await this.closeActiveSessionTx(
              tx,
              command.pcId,
              command.type === CommandType.LOCK ? 'ADMIN_LOCK' : 'SYSTEM',
              applySettlementRules,
            );
            if (closedSession) {
              sessionEvent = {
                type: 'session.closed',
                sessionId: closedSession.sessionId,
                amount: closedSession.amount,
                billableMinutes: closedSession.billableMinutes,
              };
            }
          }

          if (command.type === CommandType.LOCK) {
            // VIP balance reset logic removed to preserve debt.
          }
        }
      }

      return {
        updatedCommand,
        statusTransition,
        sessionEvent,
        adminLoginActivated,
        preserveSessionForRestart,
      };
    });

    this.broadcastCommandUpdated(result.updatedCommand);
    await this.logEvent(EventSource.SERVER, 'command.ack.received', command.pcId, {
      commandId: command.id,
      result: payload.result,
      nextStatus,
      message: payload.message ?? null,
    });
    if (result.statusTransition) {
      this.realtime.emitToAll('pc.status.changed', {
        ...result.statusTransition,
        at: new Date().toISOString(),
        sourceEvent: 'command.ack',
      });
      await this.logEvent(EventSource.SERVER, 'pc.status.changed', command.pcId, {
        previousStatus: result.statusTransition.previousStatus,
        status: result.statusTransition.status,
        sourceEvent: 'command.ack',
      });
    }
    if (result.sessionEvent) {
      if (result.updatedCommand.pc?.agentId) {
        this.realtime.emitToAgent(result.updatedCommand.pc.agentId, 'admin.support_cleared', {});
      }
      this.realtime.emitToAll('client.support_cleared', { pcId: command.pcId });
      await this.logEvent(EventSource.SERVER, result.sessionEvent.type, command.pcId, {
        sessionId: result.sessionEvent.sessionId,
        amount: result.sessionEvent.amount ?? null,
        billableMinutes: result.sessionEvent.billableMinutes ?? null,
      });
      if (result.sessionEvent.type === 'session.closed') {
        this.realtime.emitToAll('session.closed', {
          pcId: command.pcId,
          sessionId: result.sessionEvent.sessionId,
          amount: result.sessionEvent.amount ?? 0,
          billableMinutes: result.sessionEvent.billableMinutes ?? 0,
          sourceEvent: 'command.ack',
        });
        this.realtime.emitToAll('finance.changed', {
          reason: 'SESSION_CLOSED',
          pcId: command.pcId,
        });
      }
    }

    if (
      payload.result === 'SUCCESS' &&
      (command.type === CommandType.LOCK ||
        command.type === CommandType.SHUTDOWN ||
        command.type === CommandType.RESTART) &&
      !result.preserveSessionForRestart
    ) {
      await this.clearActivePresenceIfAny(command.pcId, EventSource.SERVER);
    }

    return { ok: true, command: result.updatedCommand };
  }

  @Cron(CronExpression.EVERY_10_SECONDS)
  async markTimedOutCommands(): Promise<void> {
    try {
      await this.markTimedOutCommandsCore();
    } catch (error) {
      await this.prisma.handleTransientConnectionError('CommandsTimeoutCron', error);
    }
  }

  private async markTimedOutCommandsCore(): Promise<void> {
    const timeoutSeconds = this.getCommandAckTimeoutSeconds();
    const cutoff = new Date(Date.now() - timeoutSeconds * 1000);
    const staleCommands = await this.prisma.command.findMany({
      where: {
        status: CommandStatus.SENT,
        sentAt: { lt: cutoff },
      },
      include: { pc: true },
    });

    if (staleCommands.length === 0) {
      return;
    }

    for (const command of staleCommands) {
      const updated = await this.prisma.command.update({
        where: { id: command.id },
        data: {
          status: CommandStatus.TIMEOUT,
          ackAt: new Date(),
          errorMessage: command.errorMessage ?? 'No client ack received in time',
        },
        include: { pc: true },
      });
      this.broadcastCommandUpdated(updated);
      await this.logEvent(EventSource.SERVER, 'command.timeout.ack_missing', updated.pcId, {
        commandId: updated.id,
      });
    }
  }

  @Cron(CronExpression.EVERY_10_SECONDS)
  async scanAndLockExpiredSessions(): Promise<void> {
    try {
      const activeSessions = await this.prisma.session.findMany({
        where: {
          status: 'ACTIVE',
        },
        include: {
          pc: true,
        },
      });

      if (activeSessions.length === 0) return;

      const now = Date.now();

      for (const session of activeSessions) {
        if (!session.pc) continue;

        // Bỏ qua nếu máy trạm đã tắt hoặc đang ngoại tuyến
        if (session.pc.status === PcStatus.OFFLINE) continue;

        // Lấy presence gần nhất để biết ai đang ngồi máy
        const latestPresence = await this.prisma.eventLog.findFirst({
          where: {
            pcId: session.pcId,
            eventType: {
              in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
            },
          },
          orderBy: { createdAt: 'desc' },
        });

        if (!latestPresence) continue;

        const payload = (latestPresence.payload || {}) as Record<string, unknown>;
        if (payload.isActive !== true) continue;

        const elapsedSeconds = Math.max(0, Math.floor((now - session.startedAt.getTime()) / 1000));

        // 1. Khách vãng lai nạp tiền trước
        if (latestPresence.eventType === 'guest.pc.presence') {
          const prepaidAmount = Number(payload.prepaidAmount || 0);
          if (prepaidAmount > 0) {
            const hourlyRate = await this.resolveHourlyRateForPc(session.pcId);
            const effectiveRate = hourlyRate > 0 ? hourlyRate : 12000;
            const totalAllowedSeconds = Math.floor((prepaidAmount / effectiveRate) * 3600);
            if (elapsedSeconds >= totalAllowedSeconds) {
              await this.lockExpiredSession(session.pc, session.id, 'GUEST', prepaidAmount);
            }
          }
        }

        // 2. Hội viên (không áp dụng cho VIP)
        else if (latestPresence.eventType === 'member.pc.presence') {
          const memberId = typeof payload.memberId === 'string' ? payload.memberId : null;
          if (!memberId) continue;

          const member = await this.prisma.member.findUnique({
            where: { id: memberId },
            select: { id: true, isActive: true, memberType: true, balance: true, promoBalance: true, usePromoPlayTime: true, playSeconds: true, comboExpiresAt: true, isLimitedCombo: true },
          });

          if (!member) continue;
          if (!member.isActive) {
            await this.lockExpiredSession(session.pc, session.id, 'MEMBER', 0, member.id);
            continue;
          }
          if (member.memberType === 'VIP') continue;

          let isExpired = false;

          if (member.memberType === 'COMBO') {
            if (member.comboExpiresAt && new Date() > member.comboExpiresAt) {
              isExpired = Number(member.balance) <= 0;
            } else if (member.isLimitedCombo) {
              isExpired = Number(member.playSeconds) <= 0 && Number(member.balance) <= 0;
            }
          } else {
            // Hội viên thường: hết tài khoản chính (và hết tiền KM nếu đang bật dùng KM) mới khóa
            const effectivePromo = member.usePromoPlayTime !== false ? Number(member.promoBalance) : 0;
            if (Number(member.balance) <= 0 && effectivePromo <= 0) {
              isExpired = true;
            }
          }

          if (isExpired) {
            await this.lockExpiredSession(session.pc, session.id, 'MEMBER', 0, member.id);
          }
        }
      }
    } catch {
      // Resilient background scan
    }
  }

  private async lockExpiredSession(
    pc: Pc,
    sessionId: string,
    type: 'GUEST' | 'MEMBER',
    guestPrepaidAmount = 0,
    memberId?: string,
  ): Promise<void> {
    const endedAt = new Date();
    const session = await this.prisma.session.findUnique({ where: { id: sessionId } });
    if (!session || session.status !== 'ACTIVE') return;

    const effectiveStartedAt = new Date(
      Math.max(session.startedAt.getTime(), session.createdAt.getTime()),
    );
    const durationSeconds = Math.max(0, Math.floor((endedAt.getTime() - effectiveStartedAt.getTime()) / 1000));
    const billableMinutes = Math.max(1, Math.ceil(durationSeconds / 60));

    const latestPresence = await this.prisma.eventLog.findFirst({
      where: {
        pcId: pc.id,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
      select: { eventType: true, payload: true },
    });

    const isLatestActive = this.isActivePresencePayload(latestPresence?.payload);
    const isAdminOrNonVipMember =
      type === 'MEMBER' ||
      (isLatestActive &&
        (latestPresence?.eventType === 'admin.pc.presence' ||
          latestPresence?.eventType === 'member.pc.presence'));

    let amount = 0;
    if (!isAdminOrNonVipMember) {
      const pricingStepSetting = await this.prisma.appSetting.findUnique({ where: { key: 'PRICING_STEP' } });
      const minimumChargeSetting = await this.prisma.appSetting.findUnique({ where: { key: 'MINIMUM_CHARGE' } });
      const pricingStep = pricingStepSetting ? Number(pricingStepSetting.value) : 1000;
      const minimumCharge = minimumChargeSetting ? Number(minimumChargeSetting.value) : 1000;
      const baseHourlyRate = await this.resolveHourlyRateForPc(pc.id, false);
      const activePromotions = await this.prisma.timeBasedPromotion.findMany({
        where: { isActive: true },
        select: {
          daysOfWeek: true,
          annualDates: true,
          startTime: true,
          endTime: true,
          discountPercent: true,
          isActive: true,
        },
      });

      amount = calculateSessionAmountByPromotions({
        startedAt: effectiveStartedAt,
        endedAt,
        baseHourlyRate,
        promotions: activePromotions,
        mode: 'PER_MINUTE_STARTED',
      });
      if (pricingStep > 0) {
        amount = Math.ceil(amount / pricingStep) * pricingStep;
      }
      if (amount < minimumCharge) {
        amount = minimumCharge;
      }
      if (type === 'GUEST' && guestPrepaidAmount > 0 && isLatestActive && latestPresence?.eventType === 'guest.pc.presence') {
        amount = Math.max(amount, guestPrepaidAmount);
      }
    }

    await this.prisma.session.update({
      where: { id: sessionId },
      data: {
        endedAt,
        durationSeconds,
        billableMinutes,
        amount,
        status: 'CLOSED',
        closedReason: 'SYSTEM',
      },
    });

    const previousStatus = pc.status;
    await this.prisma.pc.update({
      where: { id: pc.id },
      data: { status: PcStatus.ONLINE },
    });

    await this.clearActivePresenceIfAny(pc.id, EventSource.SERVER, endedAt, memberId);

    const sourceEvent = type === 'GUEST' ? 'guest.session.expired' : 'member.session.expired';
    await this.logEvent(EventSource.SERVER, 'session.closed', pc.id, {
      sessionId,
      amount,
      billableMinutes,
      sourceEvent,
    });
    this.realtime.emitToAll('session.closed', {
      pcId: pc.id,
      sessionId,
      amount,
      billableMinutes,
      closedReason: 'SYSTEM',
      sourceEvent,
    });
    if (amount > 0) {
      this.realtime.emitToAll('finance.changed', {
        reason: 'SESSION_EXPIRED',
        pcId: pc.id,
      });
    }

    // Xóa chat hỗ trợ
    await this.prisma.supportMessage.deleteMany({ where: { pcId: pc.id } });
    this.realtime.emitToAgent(pc.agentId, 'admin.support_cleared', {});
    this.realtime.emitToAll('client.support_cleared', { pcId: pc.id });

    // Bắn realtime đổi trạng thái sang Sẵn sàng (ONLINE) cho Server Admin App
    this.realtime.emitToAll('pc.status.changed', {
      pcId: pc.id,
      agentId: pc.agentId,
      previousStatus,
      status: PcStatus.ONLINE,
      at: endedAt.toISOString(),
      sourceEvent: type === 'GUEST' ? 'guest.session.expired' : 'member.session.expired',
    });

    // Tạo bản ghi Command LOCK và phát command.execute chuẩn cho Client Agent
    const lockCommand = await this.prisma.command.create({
      data: {
        pcId: pc.id,
        type: CommandType.LOCK,
        status: CommandStatus.SENT,
        requestedBy: 'system.expired',
        sentAt: endedAt,
      },
    });
    await this.emitCommandExecute(pc.id, pc.agentId, lockCommand);
    this.realtime.emitToAgent(pc.agentId, 'command.lock', {
      id: lockCommand.id,
      commandId: lockCommand.id,
      type: CommandType.LOCK,
      pcId: pc.id,
      agentId: pc.agentId,
      status: 'SENT',
      sentAt: endedAt.toISOString(),
      issuedAt: endedAt.toISOString(),
    });
  }

  private async createAndDispatch(
    pcId: string,
    type: CommandType,
    requestedBy?: CommandRequestedBy,
  ) {
    const requestedPc = await this.findPcById(pcId);
    if (!requestedPc) {
      throw new NotFoundException('PC not found');
    }

    const dispatchTarget = await this.resolveDispatchTargetPc(requestedPc, type);
    const pc = dispatchTarget.pc;
    const connectedSockets = dispatchTarget.connectedSockets;
    const targetPcId = pc.id;

    const inflightCommand = await this.prisma.command.findFirst({
      where: {
        pcId: targetPcId,
        type,
        status: {
          in: [CommandStatus.PENDING, CommandStatus.SENT],
        },
      },
      orderBy: { requestedAt: 'desc' },
      include: { pc: true },
    });
    if (inflightCommand) {
      if (connectedSockets > 0) {
        const inflightToDispatch =
          inflightCommand.status === CommandStatus.PENDING
            ? await this.prisma.command.update({
              where: { id: inflightCommand.id },
              data: {
                status: CommandStatus.SENT,
                sentAt: new Date(),
              },
              include: { pc: true },
            })
            : inflightCommand;

        await this.emitCommandExecute(targetPcId, pc.agentId, inflightToDispatch);
        this.broadcastCommandUpdated(inflightToDispatch);
        await this.logEvent(
          EventSource.SERVER,
          'command.redispatched.inflight',
          targetPcId,
          {
            commandId: inflightToDispatch.id,
            type: inflightToDispatch.type,
            sockets: connectedSockets,
            requestedPcId: requestedPc.id,
            targetPcId,
          },
        );

        return inflightToDispatch;
      }

      const timeoutInflight = await this.prisma.command.update({
        where: { id: inflightCommand.id },
        data: {
          status: CommandStatus.TIMEOUT,
          ackAt: new Date(),
          errorMessage: 'Agent is not connected',
        },
        include: { pc: true },
      });

      this.broadcastCommandUpdated(timeoutInflight);
      await this.logEvent(
        EventSource.SERVER,
        'command.timeout.agent_offline.inflight',
        targetPcId,
        {
          commandId: timeoutInflight.id,
          type: timeoutInflight.type,
          requestedPcId: requestedPc.id,
          targetPcId,
        },
      );
      return timeoutInflight;
    }

    const activeSession = await this.prisma.session.findFirst({
      where: {
        pcId: targetPcId,
        status: 'ACTIVE',
      },
    });
    const hasActivePresence = await this.hasAnyActivePresence(targetPcId);

    if (type === CommandType.OPEN && activeSession && pc.status === PcStatus.IN_USE) {
      const noOp = await this.prisma.command.create({
        data: {
          pcId: targetPcId,
          type,
          status: CommandStatus.ACK_SUCCESS,
          requestedBy: requestedBy?.trim() || 'admin.local',
          ackAt: new Date(),
        },
        include: { pc: true },
      });
      this.broadcastCommandUpdated(noOp);
      await this.logEvent(
        EventSource.SERVER,
        'command.noop.open_already_in_use',
        targetPcId,
        {
          commandId: noOp.id,
          requestedPcId: requestedPc.id,
          targetPcId,
        },
      );
      return noOp;
    }

    if (type === CommandType.LOCK && !activeSession && !hasActivePresence) {
      const noOp = await this.prisma.$transaction(async (tx) => {
        const command = await tx.command.create({
          data: {
            pcId: targetPcId,
            type,
            status: CommandStatus.ACK_SUCCESS,
            requestedBy: requestedBy?.trim() || 'admin.local',
            ackAt: new Date(),
          },
          include: { pc: true },
        });

        if (pc.status !== PcStatus.ONLINE) {
          await tx.pc.update({
            where: { id: pc.id },
            data: { status: PcStatus.ONLINE },
          });
        }

        return command;
      });

      this.realtime.emitToAll('pc.status.changed', {
        pcId: pc.id,
        agentId: pc.agentId,
        previousStatus: pc.status,
        status: PcStatus.ONLINE,
        at: new Date().toISOString(),
        sourceEvent: 'command.lock.noop',
      });
      this.broadcastCommandUpdated(noOp);
      await this.logEvent(
        EventSource.SERVER,
        'command.noop.lock_without_session',
        targetPcId,
        {
          commandId: noOp.id,
          requestedPcId: requestedPc.id,
          targetPcId,
        },
      );
      await this.clearActivePresenceIfAny(targetPcId, EventSource.SERVER);
      return noOp;
    }

    if (type === CommandType.LOCK && connectedSockets <= 0 && activeSession) {
      const offlineCheckout = await this.prisma.$transaction(async (tx) => {
        const existingPc = await tx.pc.findUnique({ where: { id: targetPcId } });
        const command = await tx.command.create({
          data: {
            pcId: targetPcId,
            type,
            status: CommandStatus.ACK_SUCCESS,
            requestedBy: requestedBy?.trim() || 'admin.local',
            ackAt: new Date(),
          },
          include: { pc: true },
        });

        const closedSession = await this.closeActiveSessionTx(
          tx,
          targetPcId,
          'ADMIN_LOCK',
          true,
        );

        if (!existingPc || existingPc.status === PcStatus.ONLINE) {
          return {
            command,
            closedSession,
            statusTransition: null as
              | { pcId: string; agentId: string; previousStatus: PcStatus; status: PcStatus }
              | null,
          };
        }

        const updatedPc = await tx.pc.update({
          where: { id: existingPc.id },
          data: { status: PcStatus.ONLINE },
        });

        return {
          command,
          closedSession,
          statusTransition: {
            pcId: updatedPc.id,
            agentId: updatedPc.agentId,
            previousStatus: existingPc.status,
            status: updatedPc.status,
          },
        };
      });

      this.broadcastCommandUpdated(offlineCheckout.command);
      await this.logEvent(
        EventSource.SERVER,
        'command.noop.lock_offline_checkout',
        targetPcId,
        {
          commandId: offlineCheckout.command.id,
          requestedPcId: requestedPc.id,
          targetPcId,
        },
      );

      if (offlineCheckout.statusTransition) {
        this.realtime.emitToAll('pc.status.changed', {
          ...offlineCheckout.statusTransition,
          at: new Date().toISOString(),
          sourceEvent: 'command.lock.offline_checkout',
        });
        await this.logEvent(EventSource.SERVER, 'pc.status.changed', targetPcId, {
          previousStatus: offlineCheckout.statusTransition.previousStatus,
          status: offlineCheckout.statusTransition.status,
          sourceEvent: 'command.lock.offline_checkout',
        });
      }

      if (offlineCheckout.closedSession) {
        if (offlineCheckout.command.pc?.agentId) {
          this.realtime.emitToAgent(offlineCheckout.command.pc.agentId, 'admin.support_cleared', {});
        }
        this.realtime.emitToAll('client.support_cleared', { pcId: targetPcId });
        await this.logEvent(EventSource.SERVER, 'session.closed', targetPcId, {
          sessionId: offlineCheckout.closedSession.sessionId,
          amount: offlineCheckout.closedSession.amount,
          billableMinutes: offlineCheckout.closedSession.billableMinutes,
          sourceEvent: 'command.lock.offline_checkout',
        });
        this.realtime.emitToAll('session.closed', {
          pcId: targetPcId,
          sessionId: offlineCheckout.closedSession.sessionId,
          amount: offlineCheckout.closedSession.amount,
          billableMinutes: offlineCheckout.closedSession.billableMinutes,
          closedReason: 'ADMIN_LOCK',
          sourceEvent: 'command.lock.offline_checkout',
        });
        this.realtime.emitToAll('finance.changed', {
          reason: 'SESSION_CLOSED',
          pcId: targetPcId,
        });
      }

      await this.clearActivePresenceIfAny(targetPcId, EventSource.SERVER);
      return offlineCheckout.command;
    }

    const command = await this.prisma.command.create({
      data: {
        pcId: targetPcId,
        type,
        status: CommandStatus.PENDING,
        requestedBy: requestedBy?.trim() || 'admin.local',
      },
      include: { pc: true },
    });
    this.broadcastCommandUpdated(command);
    await this.logEvent(EventSource.SERVER, 'command.created', targetPcId, {
      commandId: command.id,
      type: command.type,
      requestedPcId: requestedPc.id,
      targetPcId,
    });

    if (connectedSockets <= 0) {
      const timeoutCommand = await this.prisma.command.update({
        where: { id: command.id },
        data: {
          status: CommandStatus.TIMEOUT,
          ackAt: new Date(),
          errorMessage: 'Agent is not connected',
        },
        include: { pc: true },
      });

      this.broadcastCommandUpdated(timeoutCommand);
      await this.logEvent(
        EventSource.SERVER,
        'command.timeout.agent_offline',
        targetPcId,
        {
          commandId: timeoutCommand.id,
          requestedPcId: requestedPc.id,
          targetPcId,
        },
      );
      return timeoutCommand;
    }

    const sentCommand = await this.prisma.command.update({
      where: { id: command.id },
      data: {
        status: CommandStatus.SENT,
        sentAt: new Date(),
      },
      include: { pc: true },
    });

    if (type === CommandType.RESTART || type === CommandType.SHUTDOWN) {
      const immediateTransition = await this.prisma.$transaction(async (tx) => {
        const existingPc = await tx.pc.findUnique({ where: { id: targetPcId } });
        if (!existingPc) {
          return {
            statusTransition: null as
              | { pcId: string; agentId: string; previousStatus: PcStatus; status: PcStatus }
              | null,
            sessionClosed: null as
              | { sessionId: string; amount: number; billableMinutes: number }
              | null,
            preserveSessionForRestart: false,
          };
        }

        const preserveSessionForRestart =
          type === CommandType.RESTART
            ? await this.shouldPreserveSessionForRestartTx(tx, targetPcId)
            : false;
        const shouldCloseSession =
          type === CommandType.SHUTDOWN ||
          (type === CommandType.RESTART && !preserveSessionForRestart);
        const sessionClosed = shouldCloseSession
          ? await this.closeActiveSessionTx(
            tx,
            targetPcId,
            'SYSTEM',
            type === CommandType.SHUTDOWN,
          )
          : null;

        if (existingPc.status === PcStatus.OFFLINE) {
          return {
            statusTransition: null,
            sessionClosed,
            preserveSessionForRestart,
          };
        }

        const updatedPc = await tx.pc.update({
          where: { id: existingPc.id },
          data: { status: PcStatus.OFFLINE },
        });

        return {
          statusTransition: {
            pcId: updatedPc.id,
            agentId: updatedPc.agentId,
            previousStatus: existingPc.status,
            status: updatedPc.status,
          },
          sessionClosed,
          preserveSessionForRestart,
        };
      });

      if (immediateTransition.sessionClosed) {
        if (sentCommand.pc?.agentId) {
          this.realtime.emitToAgent(sentCommand.pc.agentId, 'admin.support_cleared', {});
        }
        this.realtime.emitToAll('client.support_cleared', { pcId: targetPcId });
        await this.logEvent(EventSource.SERVER, 'session.closed', targetPcId, {
          sessionId: immediateTransition.sessionClosed.sessionId,
          amount: immediateTransition.sessionClosed.amount,
          billableMinutes: immediateTransition.sessionClosed.billableMinutes,
          sourceEvent: 'command.dispatched.power',
        });
        this.realtime.emitToAll('session.closed', {
          pcId: targetPcId,
          sessionId: immediateTransition.sessionClosed.sessionId,
          amount: immediateTransition.sessionClosed.amount,
          billableMinutes: immediateTransition.sessionClosed.billableMinutes,
          closedReason: 'SYSTEM',
          sourceEvent: 'command.dispatched.power',
        });
        this.realtime.emitToAll('finance.changed', {
          reason: 'SESSION_CLOSED',
          pcId: targetPcId,
        });
      }

      if (immediateTransition.statusTransition) {
        this.realtime.emitToAll('pc.status.changed', {
          ...immediateTransition.statusTransition,
          at: new Date().toISOString(),
          sourceEvent: 'command.dispatched.power',
        });
        await this.logEvent(EventSource.SERVER, 'pc.status.changed', targetPcId, {
          previousStatus: immediateTransition.statusTransition.previousStatus,
          status: immediateTransition.statusTransition.status,
          sourceEvent: 'command.dispatched.power',
        });
      }

      if (!immediateTransition.preserveSessionForRestart) {
        await this.clearActivePresenceIfAny(targetPcId, EventSource.SERVER);
      }
    }

    await this.emitCommandExecute(targetPcId, pc.agentId, sentCommand);
    this.broadcastCommandUpdated(sentCommand);
    await this.logEvent(EventSource.SERVER, 'command.dispatched', targetPcId, {
      commandId: sentCommand.id,
      type: sentCommand.type,
      sockets: connectedSockets,
      requestedPcId: requestedPc.id,
      targetPcId,
      targetAgentId: pc.agentId,
    });

    return sentCommand;
  }

  private async resolveDispatchTargetPc(
    requestedPc: Pc,
    type: CommandType,
  ): Promise<{ pc: Pc; connectedSockets: number }> {
    const requestedSockets = this.realtime.countAgentSockets(requestedPc.agentId);
    if (requestedSockets > 0) {
      return { pc: requestedPc, connectedSockets: requestedSockets };
    }

    const fallbackPc = await this.findConnectedAlternativePc(requestedPc);
    if (!fallbackPc) {
      return { pc: requestedPc, connectedSockets: 0 };
    }

    const fallbackSockets = this.realtime.countAgentSockets(fallbackPc.agentId);
    if (fallbackSockets <= 0) {
      return { pc: requestedPc, connectedSockets: 0 };
    }

    await this.logEvent(EventSource.SERVER, 'command.dispatch.remapped_pc', requestedPc.id, {
      commandType: type,
      requestedPcId: requestedPc.id,
      requestedAgentId: requestedPc.agentId,
      targetPcId: fallbackPc.id,
      targetAgentId: fallbackPc.agentId,
      reason: 'requested_agent_offline',
      at: new Date().toISOString(),
    });

    return { pc: fallbackPc, connectedSockets: fallbackSockets };
  }

  private async findConnectedAlternativePc(requestedPc: Pc): Promise<Pc | null> {
    const requestedIp = this.normalizeIpKey(requestedPc.ipAddress);
    const requestedName = this.normalizeTextKey(requestedPc.name);
    if (!requestedIp && !requestedName) {
      return null;
    }

    const candidates = await this.prisma.pc.findMany({
      where: {
        id: { not: requestedPc.id },
        status: { not: PcStatus.OFFLINE },
      },
      orderBy: [{ updatedAt: 'desc' }],
    });

    let bestCandidate: Pc | null = null;
    let bestScore = Number.NEGATIVE_INFINITY;

    for (const candidate of candidates) {
      const candidateIp = this.normalizeIpKey(candidate.ipAddress);
      const candidateName = this.normalizeTextKey(candidate.name);
      const isSameIp = !!requestedIp && requestedIp === candidateIp;
      const isSameName = !!requestedName && requestedName === candidateName;
      if (!isSameIp && !isSameName) {
        continue;
      }

      const sockets = this.realtime.countAgentSockets(candidate.agentId);
      if (sockets <= 0) {
        continue;
      }

      const statusScore =
        candidate.status === PcStatus.IN_USE
          ? 40
          : candidate.status === PcStatus.ONLINE
            ? 30
            : candidate.status === PcStatus.LOCKED
              ? 20
              : 10;
      const score = sockets * 100 + statusScore;
      if (score > bestScore) {
        bestScore = score;
        bestCandidate = candidate;
      }
    }

    return bestCandidate;
  }

  private normalizeTextKey(value?: string | null): string {
    return value?.trim().toLowerCase() ?? '';
  }

  private normalizeIpKey(rawIp?: string | null): string {
    const normalized = this.normalizeTextKey(rawIp);
    if (!normalized) {
      return '';
    }

    let ip = normalized;
    if (ip.startsWith('::ffff:')) {
      ip = ip.slice(7);
    }

    if (ip.startsWith('[')) {
      const closeBracket = ip.indexOf(']');
      if (closeBracket > 1) {
        ip = ip.slice(1, closeBracket);
      }
    } else if (ip.includes('.') && ip.split(':').length === 2) {
      const separator = ip.lastIndexOf(':');
      if (separator > 0) {
        const maybePort = ip.slice(separator + 1);
        if (/^\d+$/.test(maybePort)) {
          ip = ip.slice(0, separator);
        }
      }
    }

    const zoneSeparator = ip.indexOf('%');
    if (zoneSeparator > 0) {
      ip = ip.slice(0, zoneSeparator);
    }

    return ip;
  }

  private broadcastCommandUpdated(command: {
    id: string;
    pcId: string;
    status: CommandStatus;
    type: CommandType;
    errorMessage: string | null;
  }): void {
    this.realtime.emitToAll('command.updated', {
      commandId: command.id,
      pcId: command.pcId,
      status: command.status,
      type: command.type,
      errorMessage: command.errorMessage,
      at: new Date().toISOString(),
    });
  }

  private async emitCommandExecute(
    pcId: string,
    agentId: string,
    command: {
      id: string;
      type: CommandType;
      requestedBy?: string | null;
    },
  ): Promise<void> {
    this.realtime.emitToAgent(agentId, 'command.execute', {
      commandId: command.id,
      type: command.type,
      pcId,
      agentId,
      issuedAt: new Date().toISOString(),
      isAdmin: this.hasAdminLoginMarker(command.requestedBy),
      hourlyRate:
        command.type === CommandType.OPEN ||
          command.type === CommandType.RESUME
          ? await this.resolveHourlyRateForPc(pcId)
          : undefined,
    });
  }

  private getCommandAckTimeoutSeconds(): number {
    const raw = Number(
      this.configService.get<string>('COMMAND_ACK_TIMEOUT_SECONDS') ?? '20',
    );
    if (!Number.isFinite(raw) || raw < 5) {
      return 20;
    }

    return raw;
  }

  private toPricePerMinute(hourlyRate: number): number {
    return Math.round((hourlyRate / 60) * 100) / 100;
  }

  private roundMoney(value: number): number {
    if (!Number.isFinite(value) || value < 0) {
      throw new BadRequestException('So tien khach vang lai khong hop le');
    }

    return Math.round(value * 100) / 100;
  }

  private normalizeBase64(raw: string): string | null {
    const trimmed = raw?.trim();
    if (!trimmed) {
      return null;
    }

    const markerIndex = trimmed.indexOf('base64,');
    const content =
      markerIndex >= 0 ? trimmed.slice(markerIndex + 'base64,'.length) : trimmed;
    const compact = content.replace(/\s+/g, '');
    if (!compact) {
      return null;
    }

    return compact;
  }

  private normalizeCoordinate(value?: number): number | null {
    if (typeof value !== 'number' || !Number.isFinite(value)) {
      return null;
    }

    if (value < 0 || value > 1) {
      return null;
    }

    return value;
  }

  private parseScreenshotPayload(
    payload: Prisma.JsonValue | null,
  ):
    | {
      requestId: string | null;
      imageBase64: string;
      mimeType: string | null;
      width: number | null;
      height: number | null;
      capturedAt: string | null;
    }
    | null {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return null;
    }

    const value = payload as Record<string, unknown>;
    const imageBase64 =
      typeof value.imageBase64 === 'string' ? value.imageBase64.trim() : '';
    if (!imageBase64) {
      return null;
    }

    const requestId =
      typeof value.requestId === 'string' && value.requestId.trim()
        ? value.requestId.trim()
        : null;
    const mimeType =
      typeof value.mimeType === 'string' && value.mimeType.trim()
        ? value.mimeType.trim()
        : null;
    const width =
      typeof value.width === 'number' && Number.isFinite(value.width)
        ? Math.round(value.width)
        : null;
    const height =
      typeof value.height === 'number' && Number.isFinite(value.height)
        ? Math.round(value.height)
        : null;
    const capturedAt =
      typeof value.capturedAt === 'string' && value.capturedAt.trim()
        ? value.capturedAt.trim()
        : null;

    return {
      requestId,
      imageBase64,
      mimeType,
      width,
      height,
      capturedAt,
    };
  }

  private async resolveHourlyRateForPc(pcId: string, forceMemberRate?: boolean): Promise<number> {
    const pc = await this.prisma.pc.findUnique({
      where: { id: pcId },
      include: { group: true },
    });

    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const useMemberRate = forceMemberRate ?? (await this.hasActiveMemberPresenceTx(this.prisma, pcId));
    const effectiveGroup = pc.group ?? (await this.ensureDefaultGroup(this.prisma));
    if (useMemberRate) {
      return Number(effectiveGroup.memberHourlyRate ?? effectiveGroup.hourlyRate);
    }

    return Number(effectiveGroup.hourlyRate);
  }

  private async resolveHourlyRateForPcTx(
    tx: Prisma.TransactionClient,
    pcId: string,
  ): Promise<number> {
    const pc = await tx.pc.findUnique({
      where: { id: pcId },
      include: { group: true },
    });

    if (!pc) {
      throw new NotFoundException('PC not found');
    }

    const useMemberRate = await this.hasActiveMemberPresenceTx(tx, pcId);
    const effectiveGroup = pc.group ?? (await this.ensureDefaultGroup(tx));
    if (useMemberRate) {
      return Number(effectiveGroup.memberHourlyRate ?? effectiveGroup.hourlyRate);
    }

    return Number(effectiveGroup.hourlyRate);
  }

  private async hasActiveMemberPresenceTx(
    client: PrismaService | Prisma.TransactionClient,
    pcId: string,
  ): Promise<boolean> {
    const latestPresence = await client.eventLog.findFirst({
      where: {
        pcId,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
      select: { eventType: true, payload: true },
    });

    return Boolean(
      latestPresence &&
      latestPresence.eventType === 'member.pc.presence' &&
      this.isActivePresencePayload(latestPresence.payload),
    );
  }

  private async closeActiveSessionTx(
    tx: Prisma.TransactionClient,
    pcId: string,
    closedReason: 'ADMIN_LOCK' | 'SYSTEM',
    applySettlementRules: boolean,
  ): Promise<{ sessionId: string; amount: number; billableMinutes: number } | null> {
    const activeSession = await tx.session.findFirst({
      where: {
        pcId,
        status: 'ACTIVE',
      },
      include: {
        pc: {
          select: {
            status: true,
            lastSeenAt: true,
          },
        },
      },
      orderBy: { startedAt: 'desc' },
    });

    if (!activeSession) {
      return null;
    }

    const pricingStepSetting = await tx.appSetting.findUnique({
      where: { key: 'PRICING_STEP' },
    });
    const minimumChargeSetting = await tx.appSetting.findUnique({
      where: { key: 'MINIMUM_CHARGE' },
    });
    const pricingStep = pricingStepSetting ? Number(pricingStepSetting.value) : 1000;
    const minimumCharge = minimumChargeSetting ? Number(minimumChargeSetting.value) : 1000;

    const effectiveStartedAt = new Date(
      Math.max(activeSession.startedAt.getTime(), activeSession.createdAt.getTime()),
    );
    const now = new Date();
    const endedAt =
      activeSession.pc.status === PcStatus.OFFLINE && activeSession.pc.lastSeenAt
        ? new Date(
          Math.max(
            effectiveStartedAt.getTime(),
            Math.min(now.getTime(), activeSession.pc.lastSeenAt.getTime()),
          ),
        )
        : now;
    const durationSeconds = Math.max(
      0,
      Math.floor((endedAt.getTime() - effectiveStartedAt.getTime()) / 1000),
    );
    const billableMinutes = Math.max(1, Math.ceil(durationSeconds / 60));
    const baseHourlyRate = await this.resolveHourlyRateForPcTx(tx, pcId);
    const activePromotions = await tx.timeBasedPromotion.findMany({
      where: { isActive: true },
      select: {
        daysOfWeek: true,
        annualDates: true,
        startTime: true,
        endTime: true,
        discountPercent: true,
        isActive: true,
      },
    });

    // Xác định danh tính người chơi của phiên từ presence gần nhất trên cả 3 loại
    const latestPresence = await tx.eventLog.findFirst({
      where: {
        pcId,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
      select: {
        eventType: true,
        payload: true,
        createdAt: true,
      },
    });

    let effectivePresence =
      latestPresence && this.isActivePresencePayload(latestPresence.payload)
        ? latestPresence
        : null;

    if (
      !effectivePresence &&
      latestPresence &&
      latestPresence.createdAt.getTime() >= activeSession.startedAt.getTime()
    ) {
      const sessionActivePresence = await tx.eventLog.findFirst({
        where: {
          pcId,
          eventType: {
            in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
          },
          createdAt: {
            gte: new Date(activeSession.startedAt.getTime() - 5 * 60_000),
            lte: endedAt,
          },
        },
        orderBy: { createdAt: 'desc' },
        select: {
          eventType: true,
          payload: true,
          createdAt: true,
        },
      });
      if (sessionActivePresence && this.isActivePresencePayload(sessionActivePresence.payload)) {
        effectivePresence = sessionActivePresence;
      }
    }

    const computePlayAmount = (): number => {
      let val = calculateSessionAmountByPromotions({
        startedAt: effectiveStartedAt,
        endedAt,
        baseHourlyRate,
        promotions: activePromotions,
        mode: applySettlementRules ? 'PER_MINUTE_STARTED' : 'PER_SECOND',
      });
      if (applySettlementRules) {
        if (pricingStep > 0) {
          val = Math.ceil(val / pricingStep) * pricingStep;
        }
        if (val < minimumCharge) {
          val = minimumCharge;
        }
      } else {
        val = Math.round(val * 100) / 100;
      }
      return val;
    };

    let amount = 0;

    if (effectivePresence?.eventType === 'admin.pc.presence') {
      amount = 0;
    } else if (effectivePresence?.eventType === 'member.pc.presence') {
      const payloadObj = (effectivePresence.payload ?? {}) as Record<string, unknown>;
      const memberId = typeof payloadObj.memberId === 'string' ? payloadObj.memberId : null;
      const member = memberId
        ? await tx.member.findUnique({
          where: { id: memberId },
          select: { id: true, memberType: true, balance: true, promoBalance: true, usePromoPlayTime: true },
        })
        : null;

      if (!member || member.memberType !== 'VIP') {
        // REGULAR & COMBO (kể cả không giới hạn) đã thu tiền qua nạp tiền / mua thẻ Combo -> Session.amount = 0
        amount = 0;
      } else {
        const vipWalletNow =
          Math.max(0, Number(member.balance)) +
          (member.usePromoPlayTime !== false ? Math.max(0, Number((member as any).promoBalance ?? 0)) : 0);
        // Hybrid VIP: nếu đang trừ từ ví (startedAt luôn sát hiện tại, durationSeconds < 60) thì KHÔNG thu thêm minimumCharge 1,000đ
        if (vipWalletNow > 0 && durationSeconds < 60) {
          amount = 0;
        } else {
          const playAmount = computePlayAmount();
          amount = playAmount;

          if (closedReason === 'ADMIN_LOCK') {
            const vipBalance = Number(member.balance);
            if (vipBalance > 0) {
              let covered = Math.round(Math.min(vipBalance, playAmount) * 100) / 100;
              if (covered > 0) {
                const updateResult = await tx.member.updateMany({
                  where: {
                    id: member.id,
                    balance: { gte: covered },
                  },
                  data: {
                    balance: {
                      decrement: covered,
                    },
                  },
                });

                if (updateResult.count === 0) {
                  const latest = await tx.member.findUnique({ where: { id: member.id } });
                  const actualVipBal = latest ? Math.max(0, Number(latest.balance)) : 0;
                  if (actualVipBal > 0) {
                    covered = actualVipBal;
                    await tx.member.update({
                      where: { id: member.id },
                      data: { balance: 0 },
                    });
                  } else {
                    covered = 0;
                  }
                }

                if (covered > 0) {
                  await tx.memberTransaction.create({
                    data: {
                      memberId: member.id,
                      type: MemberTransactionType.ADJUSTMENT,
                      amountDelta: -covered,
                      playSecondsDelta: 0,
                      note: 'Trừ tiền giờ chơi VIP',
                      createdBy: 'admin.desktop',
                    },
                  });
                }
              }
              amount = Math.max(0, Math.round((playAmount - covered) * 100) / 100);
            } else if (vipBalance < 0) {
              const debtSettled = Math.round(Math.abs(vipBalance) * 100) / 100;
              await tx.member.update({
                where: { id: member.id },
                data: { balance: 0 },
              });
              await tx.memberTransaction.create({
                data: {
                  memberId: member.id,
                  type: MemberTransactionType.ADJUSTMENT,
                  amountDelta: debtSettled,
                  playSecondsDelta: 0,
                  note: 'Thu nợ cũ hội viên VIP',
                  createdBy: 'admin.desktop',
                },
              });
              amount = Math.round((playAmount + debtSettled) * 100) / 100;
            }
          }
        }
      }
    } else {
      amount = computePlayAmount();
      if (
        applySettlementRules &&
        effectivePresence?.eventType === 'guest.pc.presence' &&
        effectivePresence.createdAt.getTime() >= activeSession.startedAt.getTime() - 5 * 60_000
      ) {
        const payloadObj = (effectivePresence.payload ?? {}) as Record<string, unknown>;
        const guestPrepaidAmount = Number(payloadObj.prepaidAmount || 0);
        if (guestPrepaidAmount > 0) {
          amount = Math.max(amount, guestPrepaidAmount);
        }
      }
    }

    const closedSession = await tx.session.update({
      where: { id: activeSession.id },
      data: {
        endedAt,
        durationSeconds,
        billableMinutes,
        amount,
        status: 'CLOSED',
        closedReason,
      },
    });

    await tx.supportMessage.deleteMany({
      where: { pcId },
    });

    // Chỉ tự động tất toán đơn dịch vụ và xóa hóa đơn gộp khi Admin chủ động chốt/khóa máy (ADMIN_LOCK)
    if (closedReason === 'ADMIN_LOCK') {
      try {
        const sessionOrders = await tx.pcServiceOrder.findMany({
          where: {
            pcId,
            sessionId: activeSession.id,
          },
        });

        if (sessionOrders.length > 0) {
          const paidEvents = await tx.eventLog.findMany({
            where: {
              pcId,
              eventType: 'service.order.paid',
            },
            select: { payload: true },
            orderBy: [{ createdAt: 'desc' }],
            take: 500,
          });

          const paidOrderIds = new Set<string>();
          for (const event of paidEvents) {
            if (event.payload && typeof event.payload === 'object' && !Array.isArray(event.payload)) {
              const payloadObj = event.payload as Record<string, unknown>;
              const orderIdsRaw = payloadObj.orderIds;
              if (Array.isArray(orderIdsRaw)) {
                for (const id of orderIdsRaw) {
                  if (typeof id === 'string') {
                    paidOrderIds.add(id.trim());
                  }
                }
              }
            }
          }

          const unpaidOrders = sessionOrders.filter((item) => !paidOrderIds.has(item.id));
          if (unpaidOrders.length > 0) {
            const paidAmount = unpaidOrders.reduce(
              (sum, item) => sum + Number(item.lineTotal ?? 0),
              0,
            );

            await tx.eventLog.create({
              data: {
                source: EventSource.SERVER,
                eventType: 'service.order.paid',
                pcId,
                payload: {
                  sessionId: activeSession.id,
                  orderIds: unpaidOrders.map((x) => x.id),
                  paidOrderCount: unpaidOrders.length,
                  paidAmount,
                  requestedBy: 'system.session_checkout',
                  note: 'Auto-paid on session close',
                },
              },
            });
          }
        }
      } catch (err) {
        console.error('Error auto-paying service orders on session close:', err);
      }

      try {
        await tx.appSetting.deleteMany({
          where: { key: `__TRANSFERRED_BILLS_${pcId}__` },
        });
      } catch {
        // Ignore
      }
    }

    return {
      sessionId: closedSession.id,
      amount,
      billableMinutes,
    };
  }

  private async shouldPreserveSessionForRestartTx(
    tx: Prisma.TransactionClient,
    pcId: string,
  ): Promise<boolean> {
    const latestPresence = await tx.eventLog.findFirst({
      where: {
        pcId,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
      select: {
        eventType: true,
        payload: true,
      },
    });

    if (!latestPresence || !this.isActivePresencePayload(latestPresence.payload)) {
      return false;
    }

    // Bảo lưu phiên khi restart cho khách vãng lai (cả trả trước và trả sau)
    if (latestPresence.eventType === 'guest.pc.presence') {
      return true;
    }

    // Bảo lưu phiên khi restart cho hội viên VIP
    if (latestPresence.eventType === 'member.pc.presence') {
      const payload = latestPresence.payload as Record<string, unknown>;
      const memberId = typeof payload.memberId === 'string' ? payload.memberId : null;
      if (!memberId) return false;
      const member = await tx.member.findUnique({
        where: { id: memberId },
        select: { memberType: true },
      });
      return member?.memberType === 'VIP';
    }

    return false;
  }

  private async isMemberUsingPromoPlayTimeForPcTx(
    tx: Prisma.TransactionClient,
    pcId: string,
  ): Promise<boolean> {
    const latestPresence = await tx.eventLog.findFirst({
      where: {
        pcId,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
      select: {
        eventType: true,
        payload: true,
      },
    });

    if (!latestPresence || latestPresence.eventType !== 'member.pc.presence' || !this.isActivePresencePayload(latestPresence.payload)) {
      return false;
    }

    const payload = latestPresence.payload as Record<string, unknown>;
    const memberId = typeof payload.memberId === 'string' ? payload.memberId : null;
    if (!memberId) {
      return false;
    }

    const member = await tx.member.findUnique({
      where: { id: memberId },
      select: {
        usePromoPlayTime: true,
        playSeconds: true,
        memberType: true,
        isLimitedCombo: true,
      },
    });

    return Boolean(
      member &&
      member.memberType === 'COMBO' &&
      (!member.isLimitedCombo || Number(member.playSeconds) > 0),
    );
  }

  private isActivePresencePayload(payload?: Prisma.JsonValue | null): boolean {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return false;
    }

    const value = payload as Record<string, unknown>;
    return value.isActive === true;
  }

  private async clearActivePresenceIfAny(
    pcId: string,
    source: EventSource = EventSource.SERVER,
    atDate: Date = new Date(),
    fallbackMemberId?: string,
  ): Promise<void> {
    const latestPresence = await this.prisma.eventLog.findFirst({
      where: {
        pcId,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
      select: {
        eventType: true,
        payload: true,
      },
    });

    if (!latestPresence || !this.isActivePresencePayload(latestPresence.payload)) {
      return;
    }

    const prev = (latestPresence.payload ?? {}) as Record<string, unknown>;
    const at = atDate.toISOString();

    if (latestPresence.eventType === 'guest.pc.presence') {
      await this.logEvent(source, 'guest.pc.presence', pcId, {
        isActive: false,
        displayName: typeof prev.displayName === 'string' ? prev.displayName : 'Khách vãng lai',
        prepaidAmount: 0,
        at,
      });
    } else if (latestPresence.eventType === 'member.pc.presence') {
      const memberId =
        typeof prev.memberId === 'string' ? prev.memberId : fallbackMemberId;
      await this.logEvent(source, 'member.pc.presence', pcId, {
        ...(memberId ? { memberId } : {}),
        ...(typeof prev.username === 'string' ? { username: prev.username } : {}),
        ...(typeof prev.fullName === 'string' ? { fullName: prev.fullName } : {}),
        isActive: false,
        at,
      });
    } else if (latestPresence.eventType === 'admin.pc.presence') {
      await this.logEvent(source, 'admin.pc.presence', pcId, {
        ...(typeof prev.username === 'string' ? { username: prev.username } : {}),
        ...(typeof prev.fullName === 'string' ? { fullName: prev.fullName } : {}),
        isActive: false,
        at,
      });
    }
  }

  private async hasAnyActivePresence(pcId: string): Promise<boolean> {
    const latestPresence = await this.prisma.eventLog.findFirst({
      where: {
        pcId,
        eventType: {
          in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
        },
      },
      orderBy: { createdAt: 'desc' },
      select: { payload: true },
    });

    return this.isActivePresencePayload(latestPresence?.payload);
  }

  private normalizeMacAddress(raw: string): string | null {
    const compact = raw.replace(/[^0-9a-fA-F]/g, '').toUpperCase();
    if (!/^[0-9A-F]{12}$/.test(compact)) {
      return null;
    }

    return compact;
  }

  private formatMacAddress(macHex: string): string {
    return macHex.match(/.{1,2}/g)?.join(':') ?? macHex;
  }

  private resolveWakeBroadcastAddress(
    requestedBroadcast?: string | null,
    pcIpAddress?: string | null,
  ): string {
    const requested = requestedBroadcast?.trim();
    if (requested && this.isValidIpv4(requested)) {
      return requested;
    }

    const ip = pcIpAddress?.trim();
    if (ip && this.isValidIpv4(ip)) {
      const parts = ip.split('.');
      parts[3] = '255';
      return parts.join('.');
    }

    return '255.255.255.255';
  }

  private isValidIpv4(value: string): boolean {
    const parts = value.split('.');
    if (parts.length !== 4) {
      return false;
    }

    return parts.every((part) => {
      if (!/^\d{1,3}$/.test(part)) {
        return false;
      }

      const num = Number(part);
      return Number.isInteger(num) && num >= 0 && num <= 255;
    });
  }

  private buildWakeMagicPacket(macHex: string): Buffer {
    const macBytes = Buffer.from(macHex, 'hex');
    const packet = Buffer.alloc(6 + 16 * macBytes.length, 0xff);

    for (let i = 0; i < 16; i++) {
      macBytes.copy(packet, 6 + i * macBytes.length);
    }

    return packet;
  }

  private computeSubnetBroadcast(ip: string, netmask: string): string | null {
    if (!this.isValidIpv4(ip) || !this.isValidIpv4(netmask)) {
      return null;
    }
    const ipParts = ip.split('.').map(Number);
    const maskParts = netmask.split('.').map(Number);
    return ipParts.map((octet, idx) => (octet | (~maskParts[idx] & 0xff)) & 0xff).join('.');
  }

  private async sendWakePacketOnInterface(
    packet: Buffer,
    localAddress: string | null,
    targets: string[],
    ports: number[],
  ): Promise<number> {
    const socket = dgram.createSocket('udp4');
    let sent = 0;
    try {
      await new Promise<void>((resolve, reject) => {
        socket.once('error', reject);
        if (localAddress) {
          socket.bind(0, localAddress, () => {
            socket.removeListener('error', reject);
            resolve();
          });
        } else {
          socket.bind(0, () => {
            socket.removeListener('error', reject);
            resolve();
          });
        }
      });
      socket.setBroadcast(true);

      for (const target of targets) {
        for (const port of ports) {
          await new Promise<void>((resolve) => {
            socket.send(packet, port, target, (error) => {
              if (!error) {
                sent++;
              }
              resolve();
            });
          });
        }
      }
    } catch {
      // Ignore interface bind failures on transient/virtual adapters
    } finally {
      try {
        socket.close();
      } catch {
        // Ignore close error
      }
    }
    return sent;
  }

  private async sendWakePacket(
    packet: Buffer,
    broadcastAddress: string,
    port: number,
  ): Promise<void> {
    const ports = Array.from(new Set([port, 9, 7]));
    const defaultTargets = Array.from(new Set([broadcastAddress, '255.255.255.255']));
    let totalSent = await this.sendWakePacketOnInterface(packet, null, defaultTargets, ports);

    // Also broadcast explicitly out of each active IPv4 NIC on the server so multi-NIC hosts
    // (WSL / Hyper-V / VPN / dual-LAN) always transmit the Magic Packet onto the physical LAN switch.
    const interfaces = os.networkInterfaces();
    for (const entries of Object.values(interfaces)) {
      if (!entries) continue;
      for (const iface of entries) {
        if (iface.family !== 'IPv4' || iface.internal || !this.isValidIpv4(iface.address)) {
          continue;
        }
        const subnetBroadcast = this.computeSubnetBroadcast(iface.address, iface.netmask);
        const nicTargets = new Set<string>(['255.255.255.255']);
        if (subnetBroadcast) {
          nicTargets.add(subnetBroadcast);
        }
        if (broadcastAddress && broadcastAddress !== '255.255.255.255') {
          const requestedPrefix = broadcastAddress.split('.').slice(0, 3).join('.');
          const localPrefix = iface.address.split('.').slice(0, 3).join('.');
          if (requestedPrefix === localPrefix || broadcastAddress === subnetBroadcast) {
            nicTargets.add(broadcastAddress);
          }
        }
        totalSent += await this.sendWakePacketOnInterface(
          packet,
          iface.address,
          Array.from(nicTargets),
          ports,
        );
      }
    }

    if (totalSent <= 0) {
      throw new BadRequestException('Failed to broadcast Wake-on-LAN packet on any network interface');
    }
  }

  private appendAdminLoginMarker(requestedBy?: string): string {
    const base = requestedBy?.trim() || 'admin.desktop';
    const marker = ADMIN_LOGIN_MARKER;
    if (base.endsWith(marker)) {
      return base;
    }

    const maxBaseLength = Math.max(1, 100 - marker.length);
    const trimmedBase = base.slice(0, maxBaseLength);
    return `${trimmedBase}${marker}`;
  }

  private hasAdminLoginMarker(requestedBy?: string | null): boolean {
    const value = requestedBy?.trim();
    return !!value && value.endsWith(ADMIN_LOGIN_MARKER);
  }

  private async ensureDefaultGroup(client: PrismaService | Prisma.TransactionClient) {
    const existingDefault = await client.pcGroup.findFirst({
      where: { isDefault: true },
      orderBy: { updatedAt: 'desc' },
    });
    if (existingDefault) {
      return existingDefault;
    }

    const fallbackGroup = await client.pcGroup.findFirst({
      where: { name: 'Mặc định' },
    });

    if (fallbackGroup) {
      await client.pcGroup.updateMany({
        where: { isDefault: true },
        data: { isDefault: false },
      });

      return client.pcGroup.update({
        where: { id: fallbackGroup.id },
        data: { isDefault: true },
      });
    }

    return client.pcGroup.create({
      data: {
        name: 'Mặc định',
        hourlyRate: 5000,
        memberHourlyRate: 5000,
        isDefault: true,
      },
    });
  }

  private async logEvent(
    source: EventSource,
    eventType: string,
    pcId?: string,
    payload?: Prisma.InputJsonValue,
  ): Promise<void> {
    try {
      await this.prisma.eventLog.create({
        data: {
          source,
          eventType,
          pcId,
          payload,
        },
      });
    } catch {
      // Audit logging should not break the command flow.
    }
  }
}
