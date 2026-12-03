import { Injectable, BadRequestException, NotFoundException, ConflictException } from '@nestjs/common';
import { Prisma, Member, MemberTransaction, MemberTransactionType, EventSource } from '@prisma/client';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';
import { PushNotificationsService } from '../push-notifications/push-notifications.service';
import { sendTelegramAlertIfEnabled } from '../settings/settings-telegram.service';
import {
  calculateSessionAmountByPromotions,
  getEffectiveHourlyRateAt,
} from '../pricing/time-based-billing.util';
import { TopupMemberDto } from './dto/topup-member.dto';
import { GiftMemberDto } from './dto/gift-member.dto';
import { BuyPlaytimeDto } from './dto/buy-playtime.dto';
import { AdjustBalanceDto } from './dto/adjust-balance.dto';
import { TransferBalanceDto } from './dto/transfer-balance.dto';
import { RequestTopupDto } from './dto/request-topup.dto';
import { WithdrawBalanceDto } from './dto/withdraw-balance.dto';
import {
  roundMoney,
  roundMoneyAllowNegative,
  roundMoneyZeroAllowed,
  roundMoneyAllowZero,
  getDefaultRatePerHour,
  getEffectiveHourlyRate,
  calculateRankName,
  toMemberItem,
  emitMemberAccountChanged,
  MemberItem,
} from './member-common.util';

const CLIENT_MEMBER_WITHDRAW_ENABLED_KEY = '__CLIENT_MEMBER_WITHDRAW_ENABLED__';
const DEFAULT_MEMBER_WITHDRAW_ENABLED = true;
const CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY = '__CLIENT_MEMBER_TOPUP_REQUEST_ENABLED__';
const DEFAULT_MEMBER_TOPUP_REQUEST_ENABLED = true;
const CLIENT_AUTO_APPROVE_MEMBER_TOPUP_KEY = '__CLIENT_AUTO_APPROVE_MEMBER_TOPUP__';
const DEFAULT_AUTO_APPROVE_MEMBER_TOPUP = false;
const MEMBER_WITHDRAW_REQUEST_EVENT_TYPE = 'member.withdraw.requested';
const MEMBER_TOPUP_REQUEST_EVENT_TYPE = 'member.topup.requested';

type MemberWithdrawRequestStatus = 'PENDING' | 'APPROVED' | 'REJECTED';

type MemberWithdrawRequestPayload = {
  memberId: string;
  username: string;
  fullName: string;
  amount: number;
  note: string | null;
  createdBy: string;
  agentId: string | null;
  pcId: string | null;
  pcName: string | null;
  status: MemberWithdrawRequestStatus;
  requestedAt: string;
  approvedAt?: string;
  approvedBy?: string;
  rejectedAt?: string;
  rejectedBy?: string;
  rejectNote?: string | null;
  processedAmount?: number;
  remainingBalance?: number;
  transactionId?: string;
};

type MemberTopupRequestStatus = 'PENDING' | 'APPROVED' | 'REJECTED';

type MemberTopupRequestPayload = {
  memberId: string;
  username: string;
  fullName: string;
  amount: number;
  note: string | null;
  createdBy: string;
  agentId: string | null;
  pcId: string | null;
  pcName: string | null;
  status: MemberTopupRequestStatus;
  requestedAt: string;
  approvedAt?: string;
  approvedBy?: string;
  rejectedAt?: string;
  rejectedBy?: string;
  rejectNote?: string | null;
  processedAmount?: number;
  balanceAfterTopup?: number;
  transactionId?: string;
};

@Injectable()
export class MemberFinancialService {
  constructor(
    private readonly prisma: PrismaService,
    private readonly realtime: RealtimeService,
    private readonly pushNotificationsService: PushNotificationsService,
  ) {}

  private roundMoney(value: number): number {
    return roundMoney(value);
  }

  private roundMoneyAllowNegative(value: number): number {
    return roundMoneyAllowNegative(value);
  }

  private roundMoneyZeroAllowed(value: number): number {
    return roundMoneyZeroAllowed(value);
  }

  private roundMoneyAllowZero(value: number): number {
    return roundMoneyAllowZero(value);
  }

  private getDefaultRatePerHour(): number {
    return getDefaultRatePerHour();
  }

  private calculateRankName(
    totalTopup: number,
    configs: { rankName: string; minTopup: Prisma.Decimal }[],
  ): string {
    return calculateRankName(totalTopup, configs);
  }

  private toMemberItem(member: Member, rankName?: string, availablePoints?: number) {
    return toMemberItem(member, rankName, availablePoints);
  }

  private async emitMemberAccountChanged(
    member: MemberItem,
    reason: string,
    changedBy: string,
  ): Promise<void> {
    return emitMemberAccountChanged(this.prisma, this.realtime, member, reason, changedBy);
  }

  private async getEffectiveHourlyRate(baseRate: number): Promise<number> {
    return getEffectiveHourlyRate(this.prisma, baseRate);
  }

  private async calculateTopupBonus(amount: number, tx: any): Promise<number> {
    if (amount <= 0) return 0;
    try {
      const enabledSetting = await tx.appSetting.findUnique({ where: { key: 'TOPUP_PROMO_ENABLED' } });
      if (enabledSetting?.value !== 'true') return 0;

      const tiersSetting = await tx.appSetting.findUnique({ where: { key: 'TOPUP_PROMO_TIERS' } });
      if (!tiersSetting?.value) return 0;

      const tiers = JSON.parse(tiersSetting.value);
      if (!Array.isArray(tiers) || tiers.length === 0) return 0;

      const validTiers = tiers
        .map((t: any) => ({ minAmount: Number(t.minAmount || t.MinAmount || 0), bonusRate: Number(t.bonusRate || t.BonusRate || 0) }))
        .filter((t: any) => t.minAmount > 0 && t.bonusRate > 0 && amount >= t.minAmount)
        .sort((a: any, b: any) => b.minAmount - a.minAmount);

      if (validTiers.length > 0) {
        return this.roundMoney(amount * (validTiers[0].bonusRate / 100));
      }
    } catch (e) {
      // Ignore
    }
    return 0;
  }


  /**
   * Hybrid VIP top-up settlement:
   * If a VIP member is currently playing in postpaid mode (wallet = 0, active session has postpaid debt),
   * settle the postpaid debt first from the top-up amount:
   * - Partial top-up (amount < debt): advances activeSession.startedAt proportionally so remaining debt = debt - amount; wallet stays 0.
   * - Full/excess top-up (amount >= debt): resets activeSession.startedAt = now (debt = 0); leftover (amount - debt) goes into wallet.
   */
  private async settleVipPostpaidDebtOnTopup(
    tx: Prisma.TransactionClient,
    member: Member,
    topupAmount: number,
  ): Promise<{
    settledAmount: number;
    remainingToWallet: number;
    remainingDebtAfter: number;
    activePcId: string | null;
    activeAgentId: string | null;
  }> {
    if (member.memberType !== 'VIP' || topupAmount <= 0) {
      return {
        settledAmount: 0,
        remainingToWallet: topupAmount,
        remainingDebtAfter: 0,
        activePcId: null,
        activeAgentId: null,
      };
    }

    const beforeCash = Math.max(0, Number(member.balance));
    const beforePromo =
      member.usePromoPlayTime !== false
        ? Math.max(0, Number((member as any).promoBalance ?? 0))
        : 0;
    if (beforeCash + beforePromo > 0) {
      // VIP is still covered by wallet, not in postpaid debt mode
      return {
        settledAmount: 0,
        remainingToWallet: topupAmount,
        remainingDebtAfter: 0,
        activePcId: null,
        activeAgentId: null,
      };
    }

    // Find VIP's currently active PC with an ACTIVE session
    const activePresenceRows = await tx.$queryRaw<
      { pc_id: string; agent_id: string; group_id: string | null }[]
    >`
      SELECT p.id AS pc_id, p.agent_id, p.group_id
      FROM pcs p
      WHERE p.status IN ('IN_USE', 'PAUSED')
        AND EXISTS (
          SELECT 1 FROM sessions s WHERE s.pc_id = p.id AND s.status = 'ACTIVE'
        )
        AND (
          SELECT (e.payload->>'memberId')
          FROM events_log e
          WHERE e.pc_id = p.id
            AND e.event_type IN ('member.pc.presence', 'guest.pc.presence', 'admin.pc.presence')
          ORDER BY e.created_at DESC
          LIMIT 1
        ) = ${member.id}
        AND (
          SELECT (e.payload->>'isActive')
          FROM events_log e
          WHERE e.pc_id = p.id
            AND e.event_type IN ('member.pc.presence', 'guest.pc.presence', 'admin.pc.presence')
          ORDER BY e.created_at DESC
          LIMIT 1
        ) = 'true'
      LIMIT 1
    `;

    const activePc = activePresenceRows[0];
    if (!activePc) {
      return {
        settledAmount: 0,
        remainingToWallet: topupAmount,
        remainingDebtAfter: 0,
        activePcId: null,
        activeAgentId: null,
      };
    }

    const activeSession = await tx.session.findFirst({
      where: { pcId: activePc.pc_id, status: 'ACTIVE' },
      orderBy: { startedAt: 'desc' },
    });
    if (!activeSession) {
      return {
        settledAmount: 0,
        remainingToWallet: topupAmount,
        remainingDebtAfter: 0,
        activePcId: activePc.pc_id,
        activeAgentId: activePc.agent_id,
      };
    }

    const nowMs = Date.now();
    const effectiveStartedAtMs = Math.max(
      activeSession.startedAt.getTime(),
      activeSession.createdAt.getTime(),
    );
    const elapsedSeconds = Math.max(0, Math.floor((nowMs - effectiveStartedAtMs) / 1000));
    if (elapsedSeconds <= 0) {
      return {
        settledAmount: 0,
        remainingToWallet: topupAmount,
        remainingDebtAfter: 0,
        activePcId: activePc.pc_id,
        activeAgentId: activePc.agent_id,
      };
    }

    const [defaultGroup, group, activePromotions, pricingStepSetting, minimumChargeSetting] =
      await Promise.all([
        tx.pcGroup.findFirst({ where: { isDefault: true } }),
        activePc.group_id
          ? tx.pcGroup.findUnique({ where: { id: activePc.group_id } })
          : Promise.resolve(null),
        tx.timeBasedPromotion.findMany({
          where: { isActive: true },
          select: {
            daysOfWeek: true,
            annualDates: true,
            startTime: true,
            endTime: true,
            discountPercent: true,
            isActive: true,
          },
        }),
        tx.appSetting.findUnique({ where: { key: 'PRICING_STEP' } }),
        tx.appSetting.findUnique({ where: { key: 'MINIMUM_CHARGE' } }),
      ]);

    const effectiveGroup = group ?? defaultGroup;
    const baseHourlyRate = Number(
      (effectiveGroup as any)?.memberHourlyRate ?? effectiveGroup?.hourlyRate ?? 12000,
    );
    const pricingStep = pricingStepSetting ? Number(pricingStepSetting.value) : 1000;
    const minimumCharge = minimumChargeSetting ? Number(minimumChargeSetting.value) : 1000;

    let currentDebt = calculateSessionAmountByPromotions({
      startedAt: new Date(effectiveStartedAtMs),
      endedAt: new Date(nowMs),
      baseHourlyRate,
      promotions: activePromotions,
      mode: 'PER_MINUTE_STARTED',
    });
    if (pricingStep > 0) {
      currentDebt = Math.ceil(currentDebt / pricingStep) * pricingStep;
    }
    if (currentDebt < minimumCharge) {
      currentDebt = minimumCharge;
    }

    if (currentDebt <= 0) {
      return {
        settledAmount: 0,
        remainingToWallet: topupAmount,
        remainingDebtAfter: 0,
        activePcId: activePc.pc_id,
        activeAgentId: activePc.agent_id,
      };
    }

    const settledAmount = this.roundMoney(Math.min(topupAmount, currentDebt));
    const remainingToWallet = this.roundMoney(Math.max(0, topupAmount - settledAmount));
    const remainingDebtAfter = this.roundMoney(Math.max(0, currentDebt - settledAmount));

    let nextStartedAtMs: number;
    if (remainingDebtAfter <= 0) {
      nextStartedAtMs = nowMs;
    } else {
      const currentHourlyRate = getEffectiveHourlyRateAt(
        baseHourlyRate,
        new Date(nowMs),
        activePromotions,
      );
      const effectiveRate = currentHourlyRate > 0 ? currentHourlyRate : baseHourlyRate;
      const rateBasedAdvanceSecs =
        effectiveRate > 0 ? Math.round((settledAmount / effectiveRate) * 3600) : 0;
      const proportionalAdvanceSecs = Math.round(
        elapsedSeconds * (settledAmount / currentDebt),
      );
      const advanceSeconds =
        rateBasedAdvanceSecs > 0 && rateBasedAdvanceSecs < elapsedSeconds
          ? rateBasedAdvanceSecs
          : Math.max(1, Math.min(elapsedSeconds - 1, proportionalAdvanceSecs));
      nextStartedAtMs = Math.min(nowMs - 1000, effectiveStartedAtMs + advanceSeconds * 1000);
    }

    await tx.session.update({
      where: { id: activeSession.id },
      data: { startedAt: new Date(nextStartedAtMs) },
    });

    return {
      settledAmount,
      remainingToWallet,
      remainingDebtAfter,
      activePcId: activePc.pc_id,
      activeAgentId: activePc.agent_id,
    };
  }


  async topupMember(memberId: string, payload: TopupMemberDto) {
    const amount = this.roundMoney(payload.amount);
    const createdBy = payload.createdBy?.trim() || 'admin.web';

    const [result, rankConfigs] = await this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const vipSettlement = await this.settleVipPostpaidDebtOnTopup(tx, member, amount);

      let bonusAmount = 0;
      let finalNote = payload.note ?? 'Nạp tiền';
      if (vipSettlement.settledAmount > 0) {
        if (vipSettlement.remainingDebtAfter > 0) {
          finalNote = `Nạp ${amount.toLocaleString('en-US')}đ → cấn trừ nợ trả sau ${vipSettlement.settledAmount.toLocaleString('en-US')}đ (còn nợ ${vipSettlement.remainingDebtAfter.toLocaleString('en-US')}đ)`;
        } else {
          finalNote = `Nạp ${amount.toLocaleString('en-US')}đ → cấn trừ hết nợ trả sau ${vipSettlement.settledAmount.toLocaleString('en-US')}đ, còn +${vipSettlement.remainingToWallet.toLocaleString('en-US')}đ vào ví`;
        }
      }
      if (amount > 0) {
        const bonus = await this.calculateTopupBonus(amount, tx);
        if (bonus > 0) {
          bonusAmount = bonus;
          finalNote += ` (+${bonus.toLocaleString('en-US')}đ vào TK Khuyến mãi)`;
        }
      }

      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          ...(vipSettlement.remainingToWallet > 0
            ? {
                balance: {
                  increment: vipSettlement.remainingToWallet,
                },
              }
            : {}),
          totalTopup: {
            increment: amount, // Only count original amount toward rank, not bonus
          },
          ...(bonusAmount > 0
            ? {
                promoBalance: {
                  increment: bonusAmount,
                },
              }
            : {}),
        },
      });

      const transaction = await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.TOPUP,
          amountDelta: amount,
          promoBalanceDelta: bonusAmount,
          playSecondsDelta: 0,
          note: finalNote,
          createdBy,
        },
      });

      await tx.eventLog.create({
        data: {
          source: EventSource.SERVER,
          eventType: 'member.topup',
          pcId: vipSettlement.activePcId,
          payload: {
            memberId: member.id,
            username: member.username,
            amount,
            bonusAmount,
            settledPostpaidDebt: vipSettlement.settledAmount,
            remainingPostpaidDebt: vipSettlement.remainingDebtAfter,
            creditedToWallet: vipSettlement.remainingToWallet,
            note: finalNote,
            createdBy,
            at: new Date().toISOString(),
          },
        },
      });

      const configs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });

      return [{ updatedMember, transaction, vipSettlement }, configs] as const;
    });

    const member = this.toMemberItem(
      result.updatedMember,
      this.calculateRankName(Number(result.updatedMember.totalTopup), rankConfigs),
    );
    await this.emitMemberAccountChanged(member, 'TOPUP', createdBy);
    if (result.vipSettlement.settledAmount > 0 && result.vipSettlement.activePcId) {
      this.realtime.emitToAll('pc.status.changed', {
        pcId: result.vipSettlement.activePcId,
        reason: 'VIP_TOPUP_SETTLED',
      });
      if (result.vipSettlement.activeAgentId) {
        this.realtime.emitToAgent(result.vipSettlement.activeAgentId, 'session.billing.updated', {
          estimatedAmount: result.vipSettlement.remainingDebtAfter,
          reason: 'VIP_TOPUP_SETTLED',
        });
      }
    }
    this.realtime.emitToAll('finance.changed', {
      reason: 'TOPUP',
      memberId: member.id,
      amount,
    });

    return {
      member,
      transaction: this.toTransactionItem(result.transaction),
      vipSettlement: result.vipSettlement,
    };
  }


  async giftMember(memberId: string, payload: GiftMemberDto) {
    const amount = this.roundMoney(payload.amount);
    const createdBy = payload.createdBy?.trim() || 'admin.desktop';

    const [result, rankConfigs] = await this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const finalNote = payload.note
        ? `${payload.note} (+${amount.toLocaleString('en-US')}đ vào TK Khuyến mãi)`
        : `Tặng tiền khuyến mãi (+${amount.toLocaleString('en-US')}đ vào TK Khuyến mãi)`;

      // Increment promoBalance only. Main balance and totalTopup remain untouched!
      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          promoBalance: {
            increment: amount,
          },
        },
      });

      const transaction = await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          promoBalanceDelta: amount,
          playSecondsDelta: 0,
          note: finalNote,
          createdBy,
        },
      });

      await tx.eventLog.create({
        data: {
          source: EventSource.SERVER,
          eventType: 'member.gift.playtime',
          pcId: null,
          payload: {
            memberId: member.id,
            username: member.username,
            amount,
            promoBalanceDelta: amount,
            note: finalNote,
            createdBy,
            at: new Date().toISOString(),
          },
        },
      });

      const configs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });

      return [{ updatedMember, transaction }, configs] as const;
    });

    const member = this.toMemberItem(
      result.updatedMember,
      this.calculateRankName(Number(result.updatedMember.totalTopup), rankConfigs),
    );
    await this.emitMemberAccountChanged(member, 'ADJUSTMENT', createdBy);
    this.realtime.emitToAll('finance.changed', {
      reason: 'GIFT',
      memberId: member.id,
      amount,
    });

    return {
      member,
      transaction: this.toTransactionItem(result.transaction),
    };
  }


  async buyPlaytime(memberId: string, payload: BuyPlaytimeDto) {
    throw new BadRequestException('Tính năng mua giờ chơi hiện không khả dụng.');
  }


  async getMemberTransactions(memberId: string, startDate?: string, endDate?: string) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) {
      throw new NotFoundException('Khong tim thay hoi vien');
    }

    const whereClause: any = { memberId };
    if (startDate || endDate) {
      whereClause.createdAt = {};
      if (startDate) {
        whereClause.createdAt.gte = new Date(startDate);
      }
      if (endDate) {
        const toDate = new Date(endDate);
        toDate.setHours(23, 59, 59, 999);
        whereClause.createdAt.lte = toDate;
      }
    }

    const transactions = await this.prisma.memberTransaction.findMany({
      where: whereClause,
      orderBy: [{ createdAt: 'desc' }],
      take: 500,
    });

    return {
      member: this.toMemberItem(member),
      items: transactions.map((item) => this.toTransactionItem(item)),
      total: transactions.length,
      serverTime: new Date().toISOString(),
    };
  }


  async getMemberUsageSummary(memberId: string) {
    const member = await this.prisma.member.findUnique({
      where: { id: memberId },
      select: {
        id: true,
        username: true,
        playSeconds: true,
        totalUsageSeconds: true,
      },
    });

    if (!member) {
      throw new NotFoundException('Khong tim thay hoi vien');
    }

    const latestPresenceResult = await this.prisma.$queryRaw<
      { created_at: Date; pc_name: string | null; agent_id: string | null }[]
    >`
      SELECT e.created_at, p.name as pc_name, p.agent_id
      FROM events_log e
      LEFT JOIN pcs p ON p.id = e.pc_id
      WHERE e.event_type = 'member.pc.presence'
        AND e.payload->>'memberId' = ${memberId}
        AND e.payload->>'isActive' = 'true'
      ORDER BY e.created_at DESC
      LIMIT 1
    `;
    const latestPresence = latestPresenceResult[0];

    const sessionCountResult = await this.prisma.$queryRaw<
      { count: number }[]
    >`
      SELECT CAST(COUNT(*) AS INTEGER) as count
      FROM events_log e
      WHERE e.event_type = 'member.pc.presence'
        AND e.payload->>'memberId' = ${memberId}
        AND e.payload->>'isActive' = 'true'
    `;
    const sessionCount = sessionCountResult[0]?.count || 0;

    return {
      memberId: member.id,
      username: member.username,
      lastLoginAt: latestPresence?.created_at ? new Date(latestPresence.created_at).toISOString() : null,
      lastLoginPcName: latestPresence?.pc_name || null,
      lastLoginAgentId: latestPresence?.agent_id || null,
      totalUsageSeconds: member.totalUsageSeconds || 0,
      totalUsageHours: Math.floor((member.totalUsageSeconds || 0) / 3600),
      playSeconds: member.playSeconds || 0,
      sessionUsageCount: sessionCount,
      serverTime: new Date().toISOString(),
    };
  }


  async adjustBalance(memberId: string, payload: AdjustBalanceDto) {
    const amountDelta = this.roundMoneyAllowNegative(payload.amountDelta);
    const createdBy = payload.createdBy?.trim() || 'admin.desktop';

    // Only convert POSITIVE gift adjustments into promo playtime; never convert negative deductions into free time!
    if (
      amountDelta > 0 &&
      (payload.isGift ||
        (payload.note &&
          (payload.note.toLowerCase().includes('tang tien') ||
            payload.note.toLowerCase().includes('tặng tiền'))))
    ) {
      return this.giftMember(memberId, {
        amount: amountDelta,
        ratePerHour: payload.ratePerHour,
        note: payload.note,
        createdBy,
      });
    }

    const [result, rankConfigs] = await this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const currentBalance = Number(member.balance);
      const nextBalance = currentBalance + amountDelta;
      if (nextBalance < 0) {
        throw new BadRequestException('So du sau dieu chinh khong duong');
      }

      let updatedMember: typeof member;
      if (amountDelta < 0) {
        const requiredMinBalance = Math.abs(amountDelta);
        const updateResult = await tx.member.updateMany({
          where: {
            id: member.id,
            balance: { gte: requiredMinBalance },
          },
          data: {
            balance: {
              increment: amountDelta,
            },
          },
        });
        if (updateResult.count === 0) {
          throw new BadRequestException('Số dư hiện tại không đủ để thực hiện giảm trừ');
        }
        updatedMember = await tx.member.findUniqueOrThrow({ where: { id: member.id } });
      } else {
        updatedMember = await tx.member.update({
          where: { id: member.id },
          data: {
            balance: {
              increment: amountDelta,
            },
          },
        });
      }

      const transaction = await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta,
          note: payload.note ?? 'Dieu chinh so du',
          createdBy,
        },
      });

      await tx.eventLog.create({
        data: {
          source: EventSource.SERVER,
          eventType: 'member.balance.adjusted',
          pcId: null,
          payload: {
            memberId: member.id,
            username: member.username,
            amountDelta: amountDelta,
            note: payload.note ?? 'Dieu chinh so du',
            createdBy,
            at: new Date().toISOString(),
          },
        },
      });

      const configs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });

      return [{ updatedMember, transaction }, configs] as const;
    });

    const member = this.toMemberItem(
      result.updatedMember,
      this.calculateRankName(Number(result.updatedMember.totalTopup), rankConfigs),
    );
    await this.emitMemberAccountChanged(member, 'ADJUST_BALANCE', createdBy);
    this.realtime.emitToAll('finance.changed', {
      reason: 'ADJUST_BALANCE',
      memberId: member.id,
      amountDelta,
    });

    return {
      member,
      transaction: this.toTransactionItem(result.transaction),
    };
  }


  async transferBalance(memberId: string, payload: TransferBalanceDto) {
    const amount = this.roundMoney(payload.amount);
    const createdBy = payload.createdBy?.trim() || 'admin.desktop';
    const targetUsername = payload.targetUsername.trim().toUpperCase();
    const [result, rankConfigs] = await this.prisma.$transaction(async (tx) => {
      const source = await tx.member.findUnique({ where: { id: memberId } });
      if (!source) {
        throw new NotFoundException('Khong tim thay hoi vien chuyen tien');
      }

      const target = await tx.member.findFirst({
        where: {
          username: {
            equals: targetUsername,
            mode: 'insensitive',
          },
        },
      });

      if (!target) {
        throw new NotFoundException('Khong tim thay hoi vien nhan tien');
      }

      if (source.id === target.id) {
        throw new BadRequestException('Khong the chuyen tien cho chinh minh');
      }

      if (!source.isActive || !target.isActive) {
        throw new BadRequestException('Tai khoan hoi vien khong hoat dong');
      }

      const sourceBalance = Number(source.balance);
      if (sourceBalance < amount) {
        throw new BadRequestException('Số dư tài khoản chính không đủ để chuyển tiền (không thể chuyển tiền khuyến mãi)');
      }

      const updateSourceResult = await tx.member.updateMany({
        where: {
          id: source.id,
          balance: { gte: amount },
        },
        data: {
          balance: {
            decrement: amount,
          },
        },
      });

      if (updateSourceResult.count === 0) {
        throw new BadRequestException('Số dư tài khoản chuyển không đủ hoặc đã thay đổi');
      }

      const [updatedSource, updatedTarget] = await Promise.all([
        tx.member.findUniqueOrThrow({ where: { id: source.id } }),
        tx.member.update({
          where: { id: target.id },
          data: {
            balance: {
              increment: amount,
            },
          },
        }),
      ]);

      const sourceNote =
        payload.note?.trim() || `Chuyen tien cho ${updatedTarget.username}`;
      const targetNote =
        payload.note?.trim() || `Nhan tien tu ${updatedSource.username}`;

      await tx.memberTransaction.createMany({
        data: [
          {
            memberId: updatedSource.id,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta: -amount,
            note: sourceNote,
            createdBy,
          },
          {
            memberId: updatedTarget.id,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta: amount,
            note: targetNote,
            createdBy,
          },
        ],
      });

      const configs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });

      return [
        {
          sourceMember: this.toMemberItem(updatedSource, this.calculateRankName(Number(updatedSource.totalTopup), configs)),
          targetMember: this.toMemberItem(updatedTarget, this.calculateRankName(Number(updatedTarget.totalTopup), configs)),
          amount,
          transferredAt: new Date().toISOString(),
        },
        configs,
      ] as const;
    });

    await this.logMemberTransferEvent(result, payload, createdBy);
    await this.emitMemberAccountChanged(result.sourceMember, 'TRANSFER_OUT', createdBy);
    await this.emitMemberAccountChanged(result.targetMember, 'TRANSFER_IN', createdBy);
    this.realtime.emitToAll('finance.changed', {
      reason: 'TRANSFER_BALANCE',
      memberId: result.sourceMember.id,
      targetMemberId: result.targetMember.id,
      amount: result.amount,
    });
    return result;
  }


  async requestTopup(memberId: string, payload: RequestTopupDto) {
    const topupRequestEnabled = await this.getMemberTopupRequestEnabled();
    if (!topupRequestEnabled) {
      throw new BadRequestException('Tinh nang nap tien nhanh hoi vien dang tam tat');
    }

    if (!this.realtime.hasAdminSocket()) {
      throw new BadRequestException('Hiện tại không có thu ngân (admin) online để xử lý yêu cầu nạp tiền. Vui lòng thử lại sau.');
    }

    const amount = this.roundMoney(payload.amount);
    const maxSetting = await this.prisma.appSetting.findUnique({
      where: { key: '__CLIENT_MAX_MEMBER_TOPUP_AMOUNT__' },
      select: { value: true },
    });
    const maxAmount = Number(maxSetting?.value) || 100000;
    if (amount > maxAmount) {
      throw new BadRequestException(`Số tiền nạp tối đa là ${maxAmount.toLocaleString('vi-VN')} VND cho mỗi yêu cầu`);
    }
    const createdBy = payload.createdBy?.trim() || 'client.member.topup.request';
    const note = payload.note?.trim() || null;
    const normalizedAgentId = payload.agentId?.trim() || null;

    const [member, pc] = await Promise.all([
      this.prisma.member.findUnique({ where: { id: memberId } }),
      normalizedAgentId
        ? this.prisma.pc.findFirst({
          where: {
            agentId: {
              equals: normalizedAgentId,
              mode: 'insensitive',
            },
          },
          select: {
            id: true,
            name: true,
          },
        })
        : Promise.resolve(null),
    ]);

    if (!member) {
      throw new NotFoundException('Không tìm thấy hội viên');
    }

    if (!member.isActive) {
      throw new BadRequestException('Tài khoản hội viên không hoạt động');
    }

    // Chặn spam nạp tiền:
    // 1. Chặn nếu hội viên đang có yêu cầu nạp tiền ở trạng thái PENDING
    // 2. Chặn nếu gửi quá nhanh (cooldown 5 phút giữa các yêu cầu)
    const recentTopupEvents = await this.prisma.eventLog.findMany({
      where: {
        eventType: MEMBER_TOPUP_REQUEST_EVENT_TYPE,
      },
      orderBy: {
        createdAt: 'desc',
      },
      take: 100,
    });

    const now = Date.now();
    for (const event of recentTopupEvents) {
      const p = this.parseMemberTopupRequestPayload(event.payload);
      if (!p) continue;

      if (p.memberId === member.id) {
        if (p.status === 'PENDING') {
          throw new BadRequestException(
            'Bạn đang có một yêu cầu nạp tiền chưa được xử lý. Vui lòng đợi thu ngân duyệt hoặc hủy yêu cầu trước đó.',
          );
        }

        const requestedAtMs = new Date(p.requestedAt).getTime();
        const elapsedMs = now - requestedAtMs;
        const cooldownMs = 5 * 60 * 1000; // 5 phút cooldown
        if (elapsedMs < cooldownMs) {
          const remainingSecs = Math.max(1, Math.ceil((cooldownMs - elapsedMs) / 1000));
          const waitMins = Math.floor(remainingSecs / 60);
          const waitSecs = remainingSecs % 60;
          const waitStr =
            waitMins > 0
              ? waitSecs > 0
                ? `${waitMins} phút ${waitSecs} giây`
                : `${waitMins} phút`
              : `${waitSecs} giây`;
          throw new BadRequestException(
            `Vui lòng đợi ${waitStr} trước khi gửi yêu cầu nạp tiền tiếp theo.`,
          );
        }
        break;
      }
    }

    const requestPayload: MemberTopupRequestPayload = {
      memberId: member.id,
      username: member.username,
      fullName: member.fullName,
      amount,
      note,
      createdBy,
      agentId: normalizedAgentId,
      pcId: pc?.id ?? null,
      pcName: pc?.name ?? null,
      status: 'PENDING',
      requestedAt: new Date().toISOString(),
    };

    const requestEvent = await this.prisma.eventLog.create({
      data: {
        source: createdBy.startsWith('client.') ? EventSource.CLIENT : EventSource.ADMIN,
        eventType: MEMBER_TOPUP_REQUEST_EVENT_TYPE,
        pcId: pc?.id,
        payload: requestPayload,
      },
    });

    const requestItem = this.toTopupRequestItem(requestEvent.id, requestPayload);

    const autoApprove = await this.getAutoApproveMemberTopupEnabled();
    if (autoApprove) {
      const approved = await this.approveTopupRequest(requestEvent.id, {
        approvedBy: 'system.auto_approve',
      });
      return {
        request: approved,
        status: 'APPROVED',
        message: 'Đã tự động duyệt và cộng tiền vào tài khoản hội viên',
      };
    }

    this.realtime.emitToAll('member.topup.requested', requestItem);

    // Send Web Push to awake sleeping/screen-off mobile devices
    const formattedAmount = Number(amount || 0).toLocaleString('vi-VN');
    const machine = pc?.name || normalizedAgentId || 'Máy trạm';
    const memberName = member.fullName ? `${member.fullName} (${member.username})` : member.username;
    this.pushNotificationsService
      .sendPushNotification({
        title: '💰 Yêu cầu nạp tiền hội viên',
        body: `${memberName}: +${formattedAmount} VND (${machine})`,
        icon: '/pwa-192x192.png',
        badge: '/pwa-192x192.png',
        tag: `topup-${requestEvent.id}`,
        data: {
          url: '/pcs',
          type: 'MEMBER_TOPUP_REQUEST',
          requestId: requestEvent.id,
          memberId: member.id,
          username: member.username,
          amount,
        },
      })
      .catch((err) => {
        // Log without failing main flow
        console.warn('[MemberFinancialService] Failed to send push notification:', err?.message || err);
      });

    return {
      request: requestItem,
      status: 'PENDING',
      message: 'Yêu cầu nạp tiền đã được gửi, chờ admin xác nhận',
    };
  }


  async getPendingTopupRequests() {
    const events = await this.prisma.eventLog.findMany({
      where: {
        eventType: MEMBER_TOPUP_REQUEST_EVENT_TYPE,
      },
      orderBy: {
        createdAt: 'desc',
      },
      take: 200,
    });

    const items: Array<ReturnType<MemberFinancialService['toTopupRequestItem']>> = [];
    for (const event of events) {
      const payload = this.parseMemberTopupRequestPayload(event.payload);
      if (!payload || payload.status !== 'PENDING') {
        continue;
      }

      items.push(this.toTopupRequestItem(event.id, payload));
    }

    return {
      items,
      total: items.length,
      serverTime: new Date().toISOString(),
    };
  }


  async approveTopupRequest(
    requestId: string,
    payload: { approvedBy?: string },
  ) {
    const approvedBy = payload.approvedBy?.trim() || 'admin.desktop';

    const result = await this.prisma.$transaction(async (tx) => {
      const requestEvent = await tx.eventLog.findUnique({
        where: { id: requestId },
      });

      if (!requestEvent || requestEvent.eventType !== MEMBER_TOPUP_REQUEST_EVENT_TYPE) {
        throw new NotFoundException('Không tìm thấy yêu cầu nạp tiền');
      }

      const requestPayload = this.parseMemberTopupRequestPayload(requestEvent.payload);
      if (!requestPayload) {
        throw new BadRequestException('Nội dung yêu cầu nạp tiền không hợp lệ');
      }

      if (requestPayload.status !== 'PENDING') {
        throw new ConflictException('Yêu cầu nạp tiền đã được xử lý');
      }

      const member = await tx.member.findUnique({
        where: { id: requestPayload.memberId },
      });
      if (!member) {
        throw new NotFoundException('Không tìm thấy hội viên của yêu cầu');
      }

      if (!member.isActive) {
        throw new BadRequestException('Tài khoản hội viên không hoạt động');
      }

      const vipSettlement = await this.settleVipPostpaidDebtOnTopup(tx, member, requestPayload.amount);

      let bonusAmount = 0;
      let finalNote = requestPayload.note || 'Hội viên yêu cầu nạp tiền (được duyệt)';
      if (vipSettlement.settledAmount > 0) {
        if (vipSettlement.remainingDebtAfter > 0) {
          finalNote = `Nạp ${requestPayload.amount.toLocaleString('en-US')}đ → cấn trừ nợ trả sau ${vipSettlement.settledAmount.toLocaleString('en-US')}đ (còn nợ ${vipSettlement.remainingDebtAfter.toLocaleString('en-US')}đ)`;
        } else {
          finalNote = `Nạp ${requestPayload.amount.toLocaleString('en-US')}đ → cấn trừ hết nợ trả sau ${vipSettlement.settledAmount.toLocaleString('en-US')}đ, còn +${vipSettlement.remainingToWallet.toLocaleString('en-US')}đ vào ví`;
        }
      }
      if (requestPayload.amount > 0) {
        const bonus = await this.calculateTopupBonus(requestPayload.amount, tx);
        if (bonus > 0) {
          bonusAmount = bonus;
          finalNote += ` (+${bonus.toLocaleString('en-US')}đ vào TK Khuyến mãi)`;
        }
      }

      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          ...(vipSettlement.remainingToWallet > 0
            ? {
                balance: {
                  increment: vipSettlement.remainingToWallet,
                },
              }
            : {}),
          totalTopup: {
            increment: requestPayload.amount, // Only count original amount toward rank, not bonus
          },
          ...(bonusAmount > 0
            ? {
                promoBalance: {
                  increment: bonusAmount,
                },
              }
            : {}),
        },
      });

      const transaction = await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.TOPUP,
          amountDelta: requestPayload.amount,
          promoBalanceDelta: bonusAmount,
          playSecondsDelta: 0,
          note: finalNote,
          createdBy: approvedBy,
        },
      });

      const resolvedPayload: MemberTopupRequestPayload = {
        ...requestPayload,
        status: 'APPROVED',
        approvedAt: new Date().toISOString(),
        approvedBy,
        processedAmount: requestPayload.amount,
        balanceAfterTopup: Number(updatedMember.balance),
        transactionId: transaction.id,
      };

      await tx.eventLog.update({
        where: { id: requestId },
        data: {
          payload: resolvedPayload,
        },
      });

      const rankConfigs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });

      const memberItem = this.toMemberItem(
        updatedMember,
        this.calculateRankName(Number(updatedMember.totalTopup), rankConfigs),
      );

      return {
        request: this.toTopupRequestItem(requestId, resolvedPayload),
        member: memberItem,
        transaction: this.toTransactionItem(transaction),
        vipSettlement,
      };
    });

    await this.emitMemberAccountChanged(result.member, 'TOPUP_APPROVED', approvedBy);
    if (result.vipSettlement.settledAmount > 0 && result.vipSettlement.activePcId) {
      this.realtime.emitToAll('pc.status.changed', {
        pcId: result.vipSettlement.activePcId,
        reason: 'VIP_TOPUP_SETTLED',
      });
      if (result.vipSettlement.activeAgentId) {
        this.realtime.emitToAgent(result.vipSettlement.activeAgentId, 'session.billing.updated', {
          estimatedAmount: result.vipSettlement.remainingDebtAfter,
          reason: 'VIP_TOPUP_SETTLED',
        });
      }
    }
    this.realtime.emitToAll('member.topup.resolved', {
      ...result.request,
      status: 'APPROVED',
    });
    this.realtime.emitToAll('finance.changed', {
      reason: 'TOPUP_APPROVED',
      memberId: result.member.id,
      amount: result.request.amount,
    });

    if (Number(result.request.amount ?? 0) >= 20000) {
      void sendTelegramAlertIfEnabled(
        this.prisma,
        'HIGH_TOPUP',
        `💰 <b>Nạp tiền hội viên: +${Number(result.request.amount).toLocaleString('en-US')} VND</b>\n` +
          `👤 Tài khoản: <b>${result.member.username}</b>\n` +
          `🖥️ Kênh: ${approvedBy === 'system.auto_approve' ? 'Tự duyệt máy trạm' : approvedBy}`,
      );
    }

    return {
      ...result.request,
      member: result.member,
      transaction: result.transaction,
    };
  }


  async rejectTopupRequest(
    requestId: string,
    payload: { rejectedBy?: string; note?: string },
  ) {
    const rejectedBy = payload.rejectedBy?.trim() || 'admin.desktop';
    const rejectNote = payload.note?.trim() || null;

    const requestEvent = await this.prisma.eventLog.findUnique({
      where: { id: requestId },
    });

    if (!requestEvent || requestEvent.eventType !== MEMBER_TOPUP_REQUEST_EVENT_TYPE) {
      throw new NotFoundException('Không tìm thấy yêu cầu nạp tiền');
    }

    const requestPayload = this.parseMemberTopupRequestPayload(requestEvent.payload);
    if (!requestPayload) {
      throw new BadRequestException('Nội dung yêu cầu nạp tiền không hợp lệ');
    }

    if (requestPayload.status !== 'PENDING') {
      throw new ConflictException('Yêu cầu nạp tiền đã được xử lý');
    }

    const resolvedPayload: MemberTopupRequestPayload = {
      ...requestPayload,
      status: 'REJECTED',
      rejectedAt: new Date().toISOString(),
      rejectedBy,
      rejectNote,
    };

    await this.prisma.eventLog.update({
      where: { id: requestId },
      data: {
        payload: resolvedPayload,
      },
    });

    const request = this.toTopupRequestItem(requestId, resolvedPayload);
    this.realtime.emitToAll('member.topup.resolved', {
      ...request,
      status: 'REJECTED',
    });

    return request;
  }


  async withdrawBalance(memberId: string, payload: WithdrawBalanceDto) {
    const withdrawEnabled = await this.getMemberWithdrawEnabled();
    if (!withdrawEnabled) {
      throw new BadRequestException('Tính năng rút tiền hội viên đang tạm tắt');
    }

    const amount = this.roundMoney(payload.amount);
    const createdBy = payload.createdBy?.trim() || 'client.member.withdraw';
    const note = payload.note?.trim() || null;
    const normalizedAgentId = payload.agentId?.trim() || null;

    const [member, pc] = await Promise.all([
      this.prisma.member.findUnique({ where: { id: memberId } }),
      normalizedAgentId
        ? this.prisma.pc.findFirst({
          where: {
            agentId: {
              equals: normalizedAgentId,
              mode: 'insensitive',
            },
          },
          select: {
            id: true,
            name: true,
          },
        })
        : Promise.resolve(null),
    ]);

    if (!member) {
      throw new NotFoundException('Không tìm thấy hội viên');
    }

    if (!member.isActive) {
      throw new BadRequestException('Tài khoản hội viên không hoạt động');
    }

    const currentBalance = Number(member.balance);
    if (currentBalance < amount) {
      throw new BadRequestException('Số dư không đủ để rút tiền');
    }

    const requestPayload: MemberWithdrawRequestPayload = {
      memberId: member.id,
      username: member.username,
      fullName: member.fullName,
      amount,
      note,
      createdBy,
      agentId: normalizedAgentId,
      pcId: pc?.id ?? null,
      pcName: pc?.name ?? null,
      status: 'PENDING',
      requestedAt: new Date().toISOString(),
    };

    const requestEvent = await this.prisma.eventLog.create({
      data: {
        source: createdBy.startsWith('client.') ? EventSource.CLIENT : EventSource.ADMIN,
        eventType: MEMBER_WITHDRAW_REQUEST_EVENT_TYPE,
        pcId: pc?.id,
        payload: requestPayload,
      },
    });

    const requestItem = this.toWithdrawRequestItem(requestEvent.id, requestPayload);
    this.realtime.emitToAll('member.withdraw.requested', requestItem);

    return {
      request: requestItem,
      status: 'PENDING',
      message: 'Yêu cầu rút tiền đã được gửi, chờ admin xác nhận',
    };
  }


  async getPendingWithdrawRequests() {
    const events = await this.prisma.eventLog.findMany({
      where: {
        eventType: MEMBER_WITHDRAW_REQUEST_EVENT_TYPE,
      },
      orderBy: {
        createdAt: 'desc',
      },
      take: 200,
    });

    const items: Array<ReturnType<MemberFinancialService['toWithdrawRequestItem']>> = [];
    for (const event of events) {
      const payload = this.parseMemberWithdrawRequestPayload(event.payload);
      if (!payload || payload.status !== 'PENDING') {
        continue;
      }

      items.push(this.toWithdrawRequestItem(event.id, payload));
    }

    return {
      items,
      total: items.length,
      serverTime: new Date().toISOString(),
    };
  }


  async approveWithdrawRequest(
    requestId: string,
    payload: { approvedBy?: string },
  ) {
    const approvedBy = payload.approvedBy?.trim() || 'admin.desktop';

    const result = await this.prisma.$transaction(async (tx) => {
      const requestEvent = await tx.eventLog.findUnique({
        where: { id: requestId },
      });

      if (!requestEvent || requestEvent.eventType !== MEMBER_WITHDRAW_REQUEST_EVENT_TYPE) {
        throw new NotFoundException('Không tìm thấy yêu cầu rút tiền');
      }

      const requestPayload = this.parseMemberWithdrawRequestPayload(requestEvent.payload);
      if (!requestPayload) {
        throw new BadRequestException('Nội dung yêu cầu rút tiền không hợp lệ');
      }

      if (requestPayload.status !== 'PENDING') {
        throw new ConflictException('Yêu cầu rút tiền đã được xử lý');
      }

      const member = await tx.member.findUnique({
        where: { id: requestPayload.memberId },
      });
      if (!member) {
        throw new NotFoundException('Không tìm thấy hội viên của yêu cầu');
      }

      if (!member.isActive) {
        throw new BadRequestException('Tài khoản hội viên không hoạt động');
      }

      const currentBalance = Number(member.balance);
      if (currentBalance < requestPayload.amount) {
        throw new BadRequestException('Số dư không đủ để rút tiền');
      }

      const updateResult = await tx.member.updateMany({
        where: {
          id: member.id,
          balance: { gte: requestPayload.amount },
        },
        data: {
          balance: {
            decrement: requestPayload.amount,
          },
        },
      });

      if (updateResult.count === 0) {
        throw new BadRequestException('Số dư hội viên không đủ hoặc đã thay đổi, không thể hoàn tất rút tiền');
      }

      const updatedMember = await tx.member.findUniqueOrThrow({
        where: { id: member.id },
      });

      const transaction = await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: -requestPayload.amount,
          note: requestPayload.note || 'Hội viên rút tiền (được duyệt)',
          createdBy: approvedBy,
        },
      });

      const resolvedPayload: MemberWithdrawRequestPayload = {
        ...requestPayload,
        status: 'APPROVED',
        approvedAt: new Date().toISOString(),
        approvedBy,
        processedAmount: requestPayload.amount,
        remainingBalance: Number(updatedMember.balance),
        transactionId: transaction.id,
      };

      await tx.eventLog.update({
        where: { id: requestId },
        data: {
          payload: resolvedPayload,
        },
      });

      const rankConfigs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });

      const memberItem = this.toMemberItem(
        updatedMember,
        this.calculateRankName(Number(updatedMember.totalTopup), rankConfigs),
      );

      return {
        request: this.toWithdrawRequestItem(requestId, resolvedPayload),
        member: memberItem,
        transaction: this.toTransactionItem(transaction),
      };
    });

    await this.emitMemberAccountChanged(result.member, 'WITHDRAW_APPROVED', approvedBy);
    this.realtime.emitToAll('member.withdraw.resolved', {
      ...result.request,
      status: 'APPROVED',
    });
    this.realtime.emitToAll('finance.changed', {
      reason: 'WITHDRAW_APPROVED',
      memberId: result.member.id,
      amount: result.request.amount,
    });

    return {
      ...result.request,
      member: result.member,
      transaction: result.transaction,
    };
  }


  async rejectWithdrawRequest(
    requestId: string,
    payload: { rejectedBy?: string; note?: string },
  ) {
    const rejectedBy = payload.rejectedBy?.trim() || 'admin.desktop';
    const rejectNote = payload.note?.trim() || null;

    const requestEvent = await this.prisma.eventLog.findUnique({
      where: { id: requestId },
    });

    if (!requestEvent || requestEvent.eventType !== MEMBER_WITHDRAW_REQUEST_EVENT_TYPE) {
      throw new NotFoundException('Không tìm thấy yêu cầu rút tiền');
    }

    const requestPayload = this.parseMemberWithdrawRequestPayload(requestEvent.payload);
    if (!requestPayload) {
      throw new BadRequestException('Nội dung yêu cầu rút tiền không hợp lệ');
    }

    if (requestPayload.status !== 'PENDING') {
      throw new ConflictException('Yêu cầu rút tiền đã được xử lý');
    }

    const resolvedPayload: MemberWithdrawRequestPayload = {
      ...requestPayload,
      status: 'REJECTED',
      rejectedAt: new Date().toISOString(),
      rejectedBy,
      rejectNote,
    };

    await this.prisma.eventLog.update({
      where: { id: requestId },
      data: {
        payload: resolvedPayload,
      },
    });

    const request = this.toWithdrawRequestItem(requestId, resolvedPayload);
    this.realtime.emitToAll('member.withdraw.resolved', {
      ...request,
      status: 'REJECTED',
    });

    return request;
  }


  private toTransactionItem(item: MemberTransaction) {
    return {
      id: item.id,
      memberId: item.memberId,
      type: item.type,
      amountDelta: Number(item.amountDelta),
      promoBalanceDelta: Number((item as any).promoBalanceDelta ?? 0),
      playSecondsDelta: item.playSecondsDelta,
      createdBy: item.createdBy,
      note: item.note,
      createdAt: item.createdAt.toISOString(),
    };
  }


  private async logMemberTransferEvent(
    result: {
      sourceMember: MemberItem;
      targetMember: MemberItem;
      amount: number;
      transferredAt: string;
    },
    payload: TransferBalanceDto,
    createdBy: string,
  ): Promise<void> {
    const normalizedAgentId = payload.agentId?.trim() || null;
    const eventSource = createdBy.startsWith('client.')
      ? EventSource.CLIENT
      : EventSource.ADMIN;

    let pcId: string | undefined;
    if (normalizedAgentId) {
      const pc = await this.prisma.pc.findFirst({
        where: {
          agentId: {
            equals: normalizedAgentId,
            mode: 'insensitive',
          },
        },
        select: {
          id: true,
        },
      });

      pcId = pc?.id;
    }

    try {
      await this.prisma.eventLog.create({
        data: {
          source: eventSource,
          eventType: 'member.balance.transferred',
          pcId,
          payload: {
            sourceMemberId: result.sourceMember.id,
            sourceUsername: result.sourceMember.username,
            targetMemberId: result.targetMember.id,
            targetUsername: result.targetMember.username,
            amount: result.amount,
            note: payload.note?.trim() || null,
            createdBy,
            agentId: normalizedAgentId,
            transferredAt: result.transferredAt,
          },
        },
      });
    } catch {
      // Transfer already completed, skip logging failure.
    }
  }


  private parseMemberTopupRequestPayload(
    payload?: Prisma.JsonValue | null,
  ): MemberTopupRequestPayload | null {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return null;
    }

    const value = payload as Record<string, unknown>;
    const memberId = typeof value.memberId === 'string' ? value.memberId.trim() : '';
    const username = typeof value.username === 'string' ? value.username.trim() : '';
    const fullName = typeof value.fullName === 'string' ? value.fullName.trim() : '';
    const requestedAt = typeof value.requestedAt === 'string' ? value.requestedAt.trim() : '';
    const createdBy = typeof value.createdBy === 'string' ? value.createdBy.trim() : '';
    const amount = Number(value.amount);
    const statusRaw = typeof value.status === 'string' ? value.status.trim().toUpperCase() : '';
    const processedAmountRaw =
      value.processedAmount !== undefined ? Number(value.processedAmount) : undefined;
    const balanceAfterTopupRaw =
      value.balanceAfterTopup !== undefined ? Number(value.balanceAfterTopup) : undefined;

    if (
      !memberId ||
      !username ||
      !fullName ||
      !requestedAt ||
      !createdBy ||
      !Number.isFinite(amount) ||
      amount <= 0
    ) {
      return null;
    }

    const status: MemberTopupRequestStatus =
      statusRaw === 'APPROVED' || statusRaw === 'REJECTED' || statusRaw === 'PENDING'
        ? statusRaw
        : 'PENDING';

    return {
      memberId,
      username,
      fullName,
      amount: this.roundMoneyAllowZero(amount),
      note: typeof value.note === 'string' ? value.note : null,
      createdBy,
      agentId: typeof value.agentId === 'string' ? value.agentId : null,
      pcId: typeof value.pcId === 'string' ? value.pcId : null,
      pcName: typeof value.pcName === 'string' ? value.pcName : null,
      status,
      requestedAt,
      approvedAt: typeof value.approvedAt === 'string' ? value.approvedAt : undefined,
      approvedBy: typeof value.approvedBy === 'string' ? value.approvedBy : undefined,
      rejectedAt: typeof value.rejectedAt === 'string' ? value.rejectedAt : undefined,
      rejectedBy: typeof value.rejectedBy === 'string' ? value.rejectedBy : undefined,
      rejectNote: typeof value.rejectNote === 'string' ? value.rejectNote : null,
      processedAmount: Number.isFinite(processedAmountRaw ?? NaN)
        ? processedAmountRaw
        : undefined,
      balanceAfterTopup: Number.isFinite(balanceAfterTopupRaw ?? NaN)
        ? balanceAfterTopupRaw
        : undefined,
      transactionId: typeof value.transactionId === 'string' ? value.transactionId : undefined,
    };
  }


  private toTopupRequestItem(
    requestId: string,
    payload: MemberTopupRequestPayload,
  ) {
    return {
      requestId,
      memberId: payload.memberId,
      username: payload.username,
      fullName: payload.fullName,
      amount: payload.amount,
      note: payload.note,
      createdBy: payload.createdBy,
      agentId: payload.agentId,
      pcId: payload.pcId,
      pcName: payload.pcName,
      status: payload.status,
      requestedAt: payload.requestedAt,
      approvedAt: payload.approvedAt ?? null,
      approvedBy: payload.approvedBy ?? null,
      rejectedAt: payload.rejectedAt ?? null,
      rejectedBy: payload.rejectedBy ?? null,
      rejectNote: payload.rejectNote ?? null,
      processedAmount: payload.processedAmount ?? null,
      balanceAfterTopup: payload.balanceAfterTopup ?? null,
      transactionId: payload.transactionId ?? null,
    };
  }


  private parseMemberWithdrawRequestPayload(
    payload?: Prisma.JsonValue | null,
  ): MemberWithdrawRequestPayload | null {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return null;
    }

    const value = payload as Record<string, unknown>;
    const memberId = typeof value.memberId === 'string' ? value.memberId.trim() : '';
    const username = typeof value.username === 'string' ? value.username.trim() : '';
    const fullName = typeof value.fullName === 'string' ? value.fullName.trim() : '';
    const requestedAt = typeof value.requestedAt === 'string' ? value.requestedAt.trim() : '';
    const createdBy = typeof value.createdBy === 'string' ? value.createdBy.trim() : '';
    const amount = Number(value.amount);
    const statusRaw = typeof value.status === 'string' ? value.status.trim().toUpperCase() : '';
    const processedAmountRaw =
      value.processedAmount !== undefined ? Number(value.processedAmount) : undefined;
    const remainingBalanceRaw =
      value.remainingBalance !== undefined ? Number(value.remainingBalance) : undefined;

    if (
      !memberId ||
      !username ||
      !fullName ||
      !requestedAt ||
      !createdBy ||
      !Number.isFinite(amount) ||
      amount <= 0
    ) {
      return null;
    }

    const status: MemberWithdrawRequestStatus =
      statusRaw === 'APPROVED' || statusRaw === 'REJECTED' || statusRaw === 'PENDING'
        ? statusRaw
        : 'PENDING';

    return {
      memberId,
      username,
      fullName,
      amount: this.roundMoneyAllowZero(amount),
      note: typeof value.note === 'string' ? value.note : null,
      createdBy,
      agentId: typeof value.agentId === 'string' ? value.agentId : null,
      pcId: typeof value.pcId === 'string' ? value.pcId : null,
      pcName: typeof value.pcName === 'string' ? value.pcName : null,
      status,
      requestedAt,
      approvedAt: typeof value.approvedAt === 'string' ? value.approvedAt : undefined,
      approvedBy: typeof value.approvedBy === 'string' ? value.approvedBy : undefined,
      rejectedAt: typeof value.rejectedAt === 'string' ? value.rejectedAt : undefined,
      rejectedBy: typeof value.rejectedBy === 'string' ? value.rejectedBy : undefined,
      rejectNote: typeof value.rejectNote === 'string' ? value.rejectNote : null,
      processedAmount: Number.isFinite(processedAmountRaw ?? NaN)
        ? processedAmountRaw
        : undefined,
      remainingBalance: Number.isFinite(remainingBalanceRaw ?? NaN)
        ? remainingBalanceRaw
        : undefined,
      transactionId: typeof value.transactionId === 'string' ? value.transactionId : undefined,
    };
  }


  private toWithdrawRequestItem(
    requestId: string,
    payload: MemberWithdrawRequestPayload,
  ) {
    return {
      requestId,
      memberId: payload.memberId,
      username: payload.username,
      fullName: payload.fullName,
      amount: payload.amount,
      note: payload.note,
      createdBy: payload.createdBy,
      agentId: payload.agentId,
      pcId: payload.pcId,
      pcName: payload.pcName,
      status: payload.status,
      requestedAt: payload.requestedAt,
      approvedAt: payload.approvedAt ?? null,
      approvedBy: payload.approvedBy ?? null,
      rejectedAt: payload.rejectedAt ?? null,
      rejectedBy: payload.rejectedBy ?? null,
      rejectNote: payload.rejectNote ?? null,
      processedAmount: payload.processedAmount ?? null,
      remainingBalance: payload.remainingBalance ?? null,
      transactionId: payload.transactionId ?? null,
    };
  }


  private async getMemberWithdrawEnabled(): Promise<boolean> {
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: CLIENT_MEMBER_WITHDRAW_ENABLED_KEY },
      select: { value: true },
    });

    if (!setting?.value) {
      return DEFAULT_MEMBER_WITHDRAW_ENABLED;
    }

    const normalized = setting.value.trim().toLowerCase();
    if (normalized === 'true') {
      return true;
    }

    if (normalized === 'false') {
      return false;
    }

    return DEFAULT_MEMBER_WITHDRAW_ENABLED;
  }


  private async getMemberTopupRequestEnabled(): Promise<boolean> {
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY },
      select: { value: true },
    });

    if (!setting?.value) {
      return DEFAULT_MEMBER_TOPUP_REQUEST_ENABLED;
    }

    const normalized = setting.value.trim().toLowerCase();
    if (normalized === 'true') {
      return true;
    }

    if (normalized === 'false') {
      return false;
    }

    return DEFAULT_MEMBER_TOPUP_REQUEST_ENABLED;
  }

  private async getAutoApproveMemberTopupEnabled(): Promise<boolean> {
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: CLIENT_AUTO_APPROVE_MEMBER_TOPUP_KEY },
      select: { value: true },
    });

    if (!setting?.value) {
      return DEFAULT_AUTO_APPROVE_MEMBER_TOPUP;
    }

    const normalized = setting.value.trim().toLowerCase();
    if (normalized === 'true') {
      return true;
    }

    if (normalized === 'false') {
      return false;
    }

    return DEFAULT_AUTO_APPROVE_MEMBER_TOPUP;
  }

}
