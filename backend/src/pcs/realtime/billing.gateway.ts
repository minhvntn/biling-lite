import { Logger } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { Cron, CronExpression } from '@nestjs/schedule';
import {
  ConnectedSocket,
  MessageBody,
  OnGatewayDisconnect,
  OnGatewayInit,
  SubscribeMessage,
  WebSocketGateway,
  WebSocketServer,
} from '@nestjs/websockets';
import { EventSource, PcStatus } from '@prisma/client';
import { Server, Socket } from 'socket.io';
import { CommandsService } from '../../commands/commands.service';
import { CommandAckPayload } from '../../commands/types/command-ack.type';
import { RealtimeService } from '../../realtime/realtime.service';
import { SessionsService } from '../../sessions/sessions.service';
import { PrismaService } from '../../prisma/prisma.service';
import { PcsService, PresenceTransition } from '../pcs.service';
import {
  AgentHeartbeatPayload,
  AgentHelloPayload,
} from '../types/agent-events.type';

@WebSocketGateway({
  namespace: '/billing',
  cors: {
    origin: '*',
  },
  pingInterval: 5000,
  pingTimeout: 7000,
})
export class BillingGateway implements OnGatewayInit, OnGatewayDisconnect {
  private readonly logger = new Logger(BillingGateway.name);

  @WebSocketServer()
  server!: Server;

  constructor(
    private readonly pcsService: PcsService,
    private readonly commandsService: CommandsService,
    private readonly sessionsService: SessionsService,
    private readonly configService: ConfigService,
    private readonly realtime: RealtimeService,
    private readonly prisma: PrismaService,
  ) {}

  afterInit(): void {
    this.realtime.setServer(this.server);
    this.logger.log('Billing gateway initialized');
  }

  async handleDisconnect(client: Socket): Promise<void> {
    const agentId = this.resolveAgentIdFromSocket(client);
    if (!agentId) {
      return;
    }

    // Wait one tick so socket.io room membership reflects this disconnect.
    await new Promise((resolve) => setTimeout(resolve, 150));

    if (this.realtime.countAgentSockets(agentId) > 0) {
      return;
    }

    const transition = await this.pcsService.markAgentOfflineByDisconnect(agentId);
    if (!transition) {
      return;
    }

    this.emitStatusTransition(transition, 'socket.disconnect');
    await this.sessionsService.closeActiveSessionForOfflinePc(
      transition.pc.id,
      'socket.disconnect',
    );
  }

  @SubscribeMessage('agent.hello')
  async handleAgentHello(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: AgentHelloPayload,
  ) {
    if (!payload?.agentId) {
      client.emit('agent.hello.ack', {
        ok: false,
        error: 'agentId is required',
      });
      return;
    }

    let transition: Awaited<ReturnType<PcsService['registerPresence']>>;
    try {
      transition = await this.pcsService.registerPresence(
        payload,
        this.extractClientIp(client),
      );
    } catch (error) {
      const msg = error instanceof Error ? error.message : String(error);
      if (
        msg.includes('Server has closed the connection') ||
        msg.includes("Can't reach database server") ||
        msg.includes('Connection terminated unexpectedly')
      ) {
        this.logger.warn(
          `[agent.heartbeat] Tạm mất kết nối DB (${payload.agentId}), bỏ qua nhịp heartbeat này để chờ DB nối lại.`,
        );
        return;
      }
      throw error;
    }
    this.joinPcRooms(client, transition.pc.id, transition.pc.agentId);
    this.emitStatusTransition(transition, 'agent.hello');

    const baseRate = transition.pc.group?.hourlyRate ? Number(transition.pc.group.hourlyRate) : 12000;
    const hourlyRate = await this.pcsService.getEffectiveHourlyRate(baseRate);
    const isGuestLoginEnabled = await this.pcsService.getGuestLoginEnabled();
    const activePromos = await this.pcsService.getActivePromotions();

    let activeSession = await this.pcsService.getActiveSessionForPc(transition.pc.id);
    const activePresenceKind = activeSession
      ? await this.pcsService.getActivePresenceKindForPc(transition.pc.id)
      : null;
    const resumeGuestSession =
      !!activeSession && activePresenceKind === 'GUEST';

    let guestInfo: {
      displayName: string;
      isPrepaid: boolean;
      prepaidAmount: number;
    } | null = null;

    if (resumeGuestSession) {
      const activeGuest = await this.pcsService.getActiveGuestForPc(transition.pc.id);
      const prepaidAmount = activeGuest?.prepaidAmount ?? 0;
      guestInfo = {
        displayName: activeGuest?.displayName || 'Khách vãng lai',
        isPrepaid: prepaidAmount > 0,
        prepaidAmount: prepaidAmount,
      };
    }

    // If a non-VIP member session stayed ACTIVE during a brief offline window but the client process
    // restarted fresh onto the lock screen (hasLocalActiveSession === false), close the stale session.
    const hasLocalActiveSession = (payload as AgentHelloPayload & { hasLocalActiveSession?: boolean })
      .hasLocalActiveSession;
    if (
      activeSession &&
      activePresenceKind === 'MEMBER' &&
      hasLocalActiveSession === false
    ) {
      const activeMember = await this.pcsService.getActiveMemberForPc(transition.pc.id);
      if (activeMember && activeMember.memberType !== 'VIP') {
        const endedAt = new Date();
        const durationSeconds = Math.max(
          0,
          Math.floor((endedAt.getTime() - activeSession.startedAt.getTime()) / 1000),
        );
        const billableMinutes = Math.max(0, Math.ceil(durationSeconds / 60));
        await this.prisma.session.update({
          where: { id: activeSession.id },
          data: {
            endedAt,
            durationSeconds,
            billableMinutes,
            amount: 0,
            status: 'CLOSED',
            closedReason: 'AUTO_OFFLINE',
          },
        });
        await this.prisma.eventLog.create({
          data: {
            source: EventSource.SERVER,
            eventType: 'member.pc.presence',
            pcId: transition.pc.id,
            payload: {
              isActive: false,
              memberId: activeMember.memberId,
              at: new Date().toISOString(),
            },
          },
        });
        const previousPcStatus = transition.pc.status;
        transition.pc = await this.prisma.pc.update({
          where: { id: transition.pc.id },
          data: { status: PcStatus.ONLINE },
          include: { group: true },
        });
        if (previousPcStatus !== PcStatus.ONLINE) {
          this.realtime.emitToAll('pc.status.changed', {
            pcId: transition.pc.id,
            agentId: transition.pc.agentId,
            previousStatus: previousPcStatus,
            status: PcStatus.ONLINE,
            at: new Date().toISOString(),
            sourceEvent: 'agent.hello.lock_screen_reset',
          });
        }
        activeSession = null;
      }
    }

    const billingInfo = await this.pcsService.getActiveSessionBillingForPc(transition.pc.id);
    const elapsedSeconds = billingInfo?.elapsedSeconds ?? (activeSession
      ? Math.max(
          0,
          Math.floor(
            (Date.now() -
              Math.max(
                activeSession.startedAt.getTime(),
                activeSession.createdAt.getTime(),
              )) /
              1000,
          ),
        )
      : 0);
    const estimatedAmount = billingInfo?.estimatedAmount ?? null;
    const effectiveHourlyRate = billingInfo?.hourlyRate ?? hourlyRate;

    let resumeMemberSession = false;
    let memberInfo = null;

    if (activeSession && activePresenceKind === 'MEMBER') {
      const activeMember = await this.pcsService.getActiveMemberForPc(transition.pc.id);
      if (activeMember && activeMember.memberType === 'VIP') {
        resumeMemberSession = true;
        memberInfo = {
          memberId: activeMember.memberId,
          username: activeMember.username,
          fullName: activeMember.fullName,
          memberType: activeMember.memberType,
          rank: activeMember.rank,
          balance: activeMember.balance,
        };
      }
    }

    const lastClosedReason = await this.getLastClosedReasonIfInactive(
      transition.pc.id,
      Boolean(activeSession),
    );

    client.emit('agent.hello.ack', {
      ok: true,
      pcId: transition.pc.id,
      pcName: transition.pc.name,
      groupName: transition.pc.group?.name ?? 'Mặc định',
      status: transition.pc.status,
      hourlyRate: effectiveHourlyRate,
      isGuestLoginEnabled,
      resumeGuestSession,
      guestInfo,
      resumeMemberSession,
      memberInfo,
      hasActiveSession: Boolean(activeSession),
      lastClosedReason,
      elapsedSeconds,
      estimatedAmount,
      activePromotions: activePromos,
      serverTime: new Date().toISOString(),
    });
  }

  @SubscribeMessage('agent.heartbeat')
  async handleAgentHeartbeat(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: AgentHeartbeatPayload,
  ) {
    if (!payload?.agentId) {
      client.emit('agent.heartbeat.ack', {
        ok: false,
        error: 'agentId is required',
      });
      return;
    }

    let transition: Awaited<ReturnType<PcsService['registerPresence']>>;
    try {
      transition = await this.pcsService.registerPresence(
        payload,
        this.extractClientIp(client),
      );
    } catch (error) {
      const msg = error instanceof Error ? error.message : String(error);
      if (
        msg.includes('Server has closed the connection') ||
        msg.includes("Can't reach database server") ||
        msg.includes('Connection terminated unexpectedly')
      ) {
        this.logger.warn(
          `[agent.heartbeat] Tạm mất kết nối DB (${payload.agentId}), bỏ qua nhịp heartbeat này để chờ DB nối lại.`,
        );
        return;
      }
      throw error;
    }
    this.joinPcRooms(client, transition.pc.id, transition.pc.agentId);
    this.emitStatusTransition(transition, 'agent.heartbeat');

    const baseRate = transition.pc.group?.hourlyRate ? Number(transition.pc.group.hourlyRate) : 12000;
    const hourlyRate = await this.pcsService.getEffectiveHourlyRate(baseRate);
    const isGuestLoginEnabled = await this.pcsService.getGuestLoginEnabled();
    const activePromos = await this.pcsService.getActivePromotions();

    const activeSession = await this.pcsService.getActiveSessionForPc(transition.pc.id);
    const billingInfo = await this.pcsService.getActiveSessionBillingForPc(transition.pc.id);
    const elapsedSeconds = billingInfo?.elapsedSeconds ?? (activeSession
      ? Math.max(
          0,
          Math.floor(
            (Date.now() -
              Math.max(
                activeSession.startedAt.getTime(),
                activeSession.createdAt.getTime(),
              )) /
              1000,
          ),
        )
      : 0);
    const estimatedAmount = billingInfo?.estimatedAmount ?? null;
    const effectiveHourlyRate = billingInfo?.hourlyRate ?? hourlyRate;

    const lastClosedReason = await this.getLastClosedReasonIfInactive(
      transition.pc.id,
      Boolean(activeSession),
    );

    client.emit('agent.heartbeat.ack', {
      ok: true,
      pcName: transition.pc.name,
      groupName: transition.pc.group?.name ?? 'Mặc định',
      status: transition.pc.status,
      hourlyRate: effectiveHourlyRate,
      isGuestLoginEnabled,
      hasActiveSession: Boolean(activeSession),
      lastClosedReason,
      elapsedSeconds,
      estimatedAmount,
      activePromotions: activePromos,
      serverTime: new Date().toISOString(),
    });
  }

  @SubscribeMessage('agent.hardware_info')
  async handleAgentHardwareInfo(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: any,
  ) {
    if (!payload?.agentId || !payload?.hardware) {
      return;
    }

    const pc = await this.pcsService.getPcByAgentId(payload.agentId);
    if (!pc) {
      return;
    }

    const updated = await this.pcsService.updateAutoFetchedHardware(pc.id, payload.hardware);
    this.realtime.emitToAll('pc.hardware_updated', {
      pcId: pc.id,
      pcName: pc.name,
      hardware: updated,
    });
  }

  @SubscribeMessage('agent.support_request')
  async handleSupportRequest(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: { agentId: string; message: string; category?: string },
  ) {
    if (!payload?.agentId || !payload?.message?.trim()) {
      return;
    }

    const pc = await this.pcsService.getPcByAgentId(payload.agentId);
    if (!pc) {
      return;
    }

    const saved = await this.pcsService.saveSupportMessage(
      pc.id,
      'CLIENT',
      payload.message.trim(),
      payload.category,
      pc.name,
    );

    // Emit to all admin sockets
    this.realtime.emitToAll('client.support_request', {
      id: saved.id,
      pcId: pc.id,
      pcName: pc.name,
      agentId: pc.agentId,
      message: payload.message.trim(),
      category: payload.category,
      createdAt: saved.createdAt.toISOString(),
    });

    client.emit('agent.support_request.ack', { ok: true });
  }

  @SubscribeMessage('admin.reply_support')
  async handleAdminReplySupport(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: { pcId: string; message: string; repliedBy?: string },
  ) {
    if (!payload?.pcId || !payload?.message?.trim()) {
      return;
    }

    const pc = await this.prisma.pc.findUnique({ where: { id: payload.pcId } });
    if (!pc) {
      return;
    }

    await this.pcsService.saveSupportMessage(
      pc.id,
      'ADMIN',
      payload.message.trim(),
      undefined,
      payload.repliedBy ?? 'Admin',
    );

    // Send reply to the client agent
    this.realtime.emitToAgent(pc.agentId, 'admin.support_reply', {
      message: payload.message.trim(),
      repliedBy: payload.repliedBy ?? 'Admin',
      sentAt: new Date().toISOString(),
    });

    // Mark client messages as read
    await this.pcsService.markSupportMessagesRead(pc.id);
  }

  @SubscribeMessage('agent.clear_support')
  async handleAgentClearSupport(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: { agentId: string },
  ) {
    if (!payload?.agentId) return;
    const pc = await this.pcsService.getPcByAgentId(payload.agentId);
    if (!pc) return;
    await this.pcsService.clearSupportMessages(pc.id);
  }

  @SubscribeMessage('admin.clear_support')
  async handleAdminClearSupport(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: { pcId: string },
  ) {
    if (!payload?.pcId) return;
    await this.pcsService.clearSupportMessages(payload.pcId);
  }

  @SubscribeMessage('agent.app_usage')
  async handleAgentAppUsage(
    @ConnectedSocket() client: Socket,
    @MessageBody()
    payload: {
      agentId: string;
      apps: { name: string; title?: string; isForeground?: boolean }[];
    },
  ) {
    if (!payload?.agentId || !Array.isArray(payload?.apps)) {
      return;
    }

    const pc = await this.pcsService.getPcByAgentId(payload.agentId);
    if (!pc) {
      return;
    }

    await this.pcsService.upsertAppUsage(pc.id, payload.apps);

    // Emit to admin for realtime view
    this.realtime.emitToAll('pc.app_usage_updated', {
      pcId: pc.id,
      pcName: pc.name,
      apps: payload.apps,
      at: new Date().toISOString(),
    });
  }

  @SubscribeMessage('command.ack')
  async handleCommandAck(
    @ConnectedSocket() client: Socket,
    @MessageBody() payload: CommandAckPayload,
  ) {
    if (!payload?.commandId || !payload?.agentId || !payload?.result) {
      client.emit('command.ack.response', {
        ok: false,
        reason: 'INVALID_PAYLOAD',
      });
      return;
    }

    const result = await this.commandsService.acknowledgeFromAgent(payload);
    client.emit('command.ack.response', result);
  }

  @Cron(CronExpression.EVERY_10_SECONDS)
  async markOfflineByTimeout(): Promise<void> {
    try {
      const timeoutSeconds = this.getOfflineTimeoutSeconds();
      const transitions = await this.pcsService.markStaleAgentsOffline(
        timeoutSeconds,
      );

      for (const transition of transitions) {
        this.emitStatusTransition(transition, 'presence.timeout');
        await this.sessionsService.closeActiveSessionForOfflinePc(
          transition.pc.id,
          'presence.timeout',
        );
      }
    } catch (err) {
      // Ignore database errors to avoid crashing backend during temporary connection loss
    }
  }

  private getOfflineTimeoutSeconds(): number {
    const configured = Number(
      this.configService.get<string>('AGENT_OFFLINE_TIMEOUT_SECONDS') ?? '30',
    );

    if (!Number.isFinite(configured) || configured < 10) {
      return 30;
    }

    return configured;
  }

  private emitStatusTransition(
    transition: PresenceTransition,
    sourceEvent: string,
  ): void {
    const { pc, previousStatus } = transition;
    const hasStatusChange = previousStatus === null || previousStatus !== pc.status;

    if (!hasStatusChange) {
      return;
    }

    this.realtime.emitToAll('pc.status.changed', {
      pcId: pc.id,
      agentId: pc.agentId,
      previousStatus: previousStatus ?? PcStatus.OFFLINE,
      status: pc.status,
      at: new Date().toISOString(),
      sourceEvent,
    });

    this.logger.log(
      `PC ${pc.agentId} status ${previousStatus ?? 'UNKNOWN'} -> ${pc.status} via ${sourceEvent}`,
    );
  }

  private joinPcRooms(client: Socket, pcId: string, agentId: string): void {
    client.data.agentId = agentId;
    client.data.pcId = pcId;
    client.join(`pc:${pcId}`);
    client.join(`agent:${agentId}`);
  }

  private resolveAgentIdFromSocket(client: Socket): string | null {
    const fromData =
      typeof client.data?.agentId === 'string' ? client.data.agentId.trim() : '';
    if (fromData) {
      return fromData;
    }

    for (const room of client.rooms) {
      if (!room.startsWith('agent:')) {
        continue;
      }

      const agentId = room.slice('agent:'.length).trim();
      if (agentId) {
        return agentId;
      }
    }

    return null;
  }

  private async getLastClosedReasonIfInactive(
    pcId: string,
    hasActiveSession: boolean,
  ): Promise<string | null> {
    if (hasActiveSession) {
      return null;
    }

    const lastClosed = await this.prisma.session.findFirst({
      where: {
        pcId,
        status: 'CLOSED',
      },
      orderBy: [{ endedAt: 'desc' }, { updatedAt: 'desc' }],
      select: {
        closedReason: true,
      },
    });

    return lastClosed?.closedReason ?? null;
  }

  private extractClientIp(client: Socket): string | undefined {
    const forwardedFor = client.handshake.headers['x-forwarded-for'];
    const firstForwarded =
      typeof forwardedFor === 'string'
        ? forwardedFor.split(',')[0]?.trim()
        : undefined;

    return firstForwarded ?? client.handshake.address ?? undefined;
  }
}
