import { assertComboWindowAllowed } from '../combos/combo-window.util';
import {
  Injectable,
  NotFoundException,
  BadRequestException,
  ConflictException,
  UnauthorizedException,
  Optional,
} from '@nestjs/common';
import * as fs from 'fs';
import * as path from 'path';
import { Response } from 'express';
import { ConfigService } from '@nestjs/config';
import {
  Prisma,
  Member,
  MemberTransaction,
  MemberTransactionType,
  PcStatus,
  EventLog,
  EventSource,
} from '@prisma/client';
import * as bcrypt from 'bcrypt';
import { createHash, randomBytes } from 'crypto';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';
import { PushNotificationsService } from '../push-notifications/push-notifications.service';
import { PcsService } from '../pcs/pcs.service';
import { MemberFinancialService } from './member-financial.service';
import { MemberGamificationService, LOYALTY_USAGE_CREATED_BY, LOYALTY_REDEEM_NOTE_PREFIX, LOYALTY_REDEEM_CREATED_BY } from './member-gamification.service';

import { GcafeSyncService } from './gcafe-sync.service';

import { BuyPlaytimeDto } from './dto/buy-playtime.dto';
import { CreateMemberDto } from './dto/create-member.dto';
import { TopupMemberDto } from './dto/topup-member.dto';
import { AdjustBalanceDto } from './dto/adjust-balance.dto';
import { GiftMemberDto } from './dto/gift-member.dto';
import { MemberLoginDto } from './dto/member-login.dto';
import { UpdateMemberDto } from './dto/update-member.dto';
import { TransferBalanceDto } from './dto/transfer-balance.dto';
import { WithdrawBalanceDto } from './dto/withdraw-balance.dto';
import { RequestTopupDto } from './dto/request-topup.dto';
import { UpdateLoyaltySettingsDto } from './dto/update-loyalty-settings.dto';
import { RecordMemberUsageDto } from './dto/record-member-usage.dto';
import { RedeemLoyaltyPointsDto } from './dto/redeem-loyalty-points.dto';
import { RedeemPromoTimeDto } from './dto/redeem-promo-time.dto';
import { SetMemberPresenceDto } from './dto/set-member-presence.dto';
import { SetAdminPresenceDto } from './dto/set-admin-presence.dto';
import { UpdateLoyaltyRankDto } from './dto/update-loyalty-rank.dto';
import { UpdateSpinPrizeSettingsDto } from './dto/update-spin-prize-settings.dto';
import { UpdateHorseRaceSettingsDto } from './dto/update-horse-race-settings.dto';
import { PetLoyaltyPointsDto } from './dto/pet-loyalty-points.dto';
import { LoyaltyDailyCheckinDto } from './dto/loyalty-daily-checkin.dto';
import { HorseRaceDto } from './dto/horse-race.dto';
import { UpdateLuckyEnvelopeSettingsDto } from './dto/lucky-envelope-settings.dto';
import { OpenLuckyEnvelopeDto } from './dto/open-lucky-envelope.dto';
import { CleanupInactiveMembersDto } from './dto/cleanup-inactive-members.dto';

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
  findMemberActivePc,
  extractActiveMemberId,
  ACTIVE_PRESENCE_EVENT_TYPES,
  MemberItem,
} from './member-common.util';

const MEMBER_PASSWORD_BCRYPT_ROUNDS = 10;

@Injectable()
export class MembersService {
  private financialService: MemberFinancialService;
  private gamificationService: MemberGamificationService;
  private gcafeSyncService: GcafeSyncService;

  constructor(
    private readonly prisma: PrismaService,
    private readonly configService: ConfigService,
    private readonly realtime: RealtimeService,
    private readonly pushNotificationsService: PushNotificationsService,
    private readonly pcsService: PcsService,
    @Optional() financialService?: MemberFinancialService,
    @Optional() gamificationService?: MemberGamificationService,
    @Optional() gcafeSyncService?: GcafeSyncService,
  ) {
    this.financialService =
      financialService ||
      new MemberFinancialService(
        this.prisma,
        this.realtime,
        this.pushNotificationsService,
      );
    this.gamificationService =
      gamificationService ||
      new MemberGamificationService(
        this.prisma,
        this.realtime,
        this.pcsService,
      );
    this.gcafeSyncService =
      gcafeSyncService || new GcafeSyncService(this.prisma);
  }

  // --- Financial Service Delegation ---
  async topupMember(memberId: string, payload: TopupMemberDto) {
    return this.financialService.topupMember(memberId, payload);
  }

  async giftMember(memberId: string, payload: GiftMemberDto) {
    return this.financialService.giftMember(memberId, payload);
  }

  async buyPlaytime(memberId: string, payload: BuyPlaytimeDto) {
    return this.financialService.buyPlaytime(memberId, payload);
  }

  async getMemberTransactions(memberId: string, startDate?: string, endDate?: string) {
    return this.financialService.getMemberTransactions(memberId, startDate, endDate);
  }

  async getMemberUsageSummary(memberId: string) {
    return this.financialService.getMemberUsageSummary(memberId);
  }

  async adjustBalance(memberId: string, payload: AdjustBalanceDto) {
    return this.financialService.adjustBalance(memberId, payload);
  }

  async transferBalance(memberId: string, payload: TransferBalanceDto) {
    return this.financialService.transferBalance(memberId, payload);
  }

  async requestTopup(memberId: string, payload: RequestTopupDto) {
    return this.financialService.requestTopup(memberId, payload);
  }

  async getPendingTopupRequests() {
    return this.financialService.getPendingTopupRequests();
  }

  async approveTopupRequest(requestId: string, payload: { note?: string; approvedBy?: string }) {
    return this.financialService.approveTopupRequest(requestId, payload);
  }

  async rejectTopupRequest(requestId: string, payload: { note?: string; rejectedBy?: string }) {
    return this.financialService.rejectTopupRequest(requestId, payload);
  }

  async withdrawBalance(memberId: string, payload: WithdrawBalanceDto) {
    return this.financialService.withdrawBalance(memberId, payload);
  }

  async getPendingWithdrawRequests() {
    return this.financialService.getPendingWithdrawRequests();
  }

  async approveWithdrawRequest(requestId: string, payload: { note?: string; approvedBy?: string }) {
    return this.financialService.approveWithdrawRequest(requestId, payload);
  }

  async rejectWithdrawRequest(requestId: string, payload: { note?: string; rejectedBy?: string }) {
    return this.financialService.rejectWithdrawRequest(requestId, payload);
  }

  // --- Gamification Service Delegation ---
  async getLoyaltySettings() {
    return this.gamificationService.getLoyaltySettings();
  }

  async updateLoyaltySettings(payload: UpdateLoyaltySettingsDto) {
    return this.gamificationService.updateLoyaltySettings(payload);
  }

  async getLoyaltyRanks() {
    return this.gamificationService.getLoyaltyRanks();
  }

  async updateLoyaltyRank(rankId: string, payload: UpdateLoyaltyRankDto) {
    return this.gamificationService.updateLoyaltyRank(rankId, payload);
  }

  async rebuildRanks(maxThreshold: number) {
    return this.gamificationService.rebuildRanks(maxThreshold);
  }

  async getHorseRaceSettings() {
    return this.gamificationService.getHorseRaceSettings();
  }

  async updateHorseRaceSettings(payload: UpdateHorseRaceSettingsDto) {
    return this.gamificationService.updateHorseRaceSettings(payload);
  }

  async runHorseRace(memberId: string, payload: HorseRaceDto) {
    return this.gamificationService.runHorseRace(memberId, payload);
  }

  async getLuckyEnvelopeSettings(memberId?: string) {
    return this.gamificationService.getLuckyEnvelopeSettings(memberId);
  }

  async updateLuckyEnvelopeSettings(payload: UpdateLuckyEnvelopeSettingsDto) {
    return this.gamificationService.updateLuckyEnvelopeSettings(payload);
  }

  async openLuckyEnvelope(memberId: string, payload: OpenLuckyEnvelopeDto) {
    return this.gamificationService.openLuckyEnvelope(memberId, payload);
  }

  async getLoyaltySpinSettings() {
    return this.gamificationService.getLoyaltySpinSettings();
  }

  async updateLoyaltySpinSettings(payload: UpdateSpinPrizeSettingsDto) {
    return this.gamificationService.updateLoyaltySpinSettings(payload);
  }

  async spinLoyaltyPoints(memberId: string, payload: { createdBy?: string; note?: string }) {
    return this.gamificationService.spinLoyaltyPoints(memberId, payload);
  }

  async getMemberLoyalty(memberId: string) {
    return this.gamificationService.getMemberLoyalty(memberId);
  }

  async recordMemberUsage(memberId: string, payload: RecordMemberUsageDto) {
    return this.gamificationService.recordMemberUsage(memberId, payload);
  }

  async redeemLoyaltyPoints(memberId: string, payload: RedeemLoyaltyPointsDto) {
    return this.gamificationService.redeemLoyaltyPoints(memberId, payload);
  }

  async claimDailyLoyaltyCheckin(memberId: string, payload: LoyaltyDailyCheckinDto) {
    return this.gamificationService.claimDailyLoyaltyCheckin(memberId, payload);
  }

  async applyPetLoyaltyPoints(memberId: string, payload: PetLoyaltyPointsDto) {
    return this.gamificationService.applyPetLoyaltyPoints(memberId, payload);
  }

  async getMemberDailyMissions(memberId: string) {
    return this.gamificationService.getMemberDailyMissions(memberId);
  }

  async claimDailyMission(memberId: string, missionId: string) {
    return this.gamificationService.claimDailyMission(memberId, missionId);
  }

  async updatePromoPlayTimeMode(memberId: string, usePromoPlayTime: boolean) {
    return this.gamificationService.updatePromoPlayTimeMode(memberId, usePromoPlayTime);
  }

  async redeemPromoPlayTime(memberId: string, payload: RedeemPromoTimeDto) {
    return this.gamificationService.redeemPromoPlayTime(memberId, payload);
  }

  async getLeaderboard(period: string = 'all', currentMemberId?: string) {
    return this.gamificationService.getLeaderboard(period, currentMemberId);
  }

  // --- GCafe Sync Delegation ---
  async importGcafe(
    file?: { buffer: Buffer; originalname: string },
    filePath?: string,
    mode: 'merge' | 'replace' = 'merge',
  ) {
    return this.gcafeSyncService.importGcafe(file, filePath, mode);
  }


  private roundMoneyZeroAllowed(value: number): number {
    return roundMoneyZeroAllowed(value);
  }

  private roundMoneyAllowZero(value: number): number {
    return roundMoneyAllowZero(value);
  }

  async buildLoyaltySnapshot(memberId: string, tx?: any) {
    return this.gamificationService.buildLoyaltySnapshot(memberId, tx);
  }

  async getLoyaltySettingsItem(tx?: any) {
    return this.gamificationService.getLoyaltySettingsItem(tx);
  }

  // --- Core Member Management ---
  async getMembers(
    search?: string,
    memberType?: string,
    limit?: number,
    hideInactive = true,
  ) {
    const keyword = search?.trim();
    let where: Prisma.MemberWhereInput = {};

    if (keyword) {
      where.OR = [
        { username: { contains: keyword, mode: 'insensitive' } },
        { fullName: { contains: keyword, mode: 'insensitive' } },
        { phone: { contains: keyword, mode: 'insensitive' } },
        { identityNumber: { contains: keyword, mode: 'insensitive' } },
      ];
    } else if (hideInactive) {
      // Auto-hide members with no login activity in the last 30 days (1 month)
      const oneMonthAgo = new Date(Date.now() - 30 * 24 * 60 * 60 * 1000);
      const recentPresenceEvents = await this.prisma.eventLog.findMany({
        where: {
          eventType: 'member.pc.presence',
          createdAt: { gte: oneMonthAgo },
        },
        select: { payload: true },
        take: 5000,
      });
      const recentActiveMemberIds: string[] = [];
      for (const ev of recentPresenceEvents) {
        const p = ev.payload as any;
        if (p?.memberId && typeof p.memberId === 'string') {
          recentActiveMemberIds.push(p.memberId);
        }
      }

      where.OR = [
        { createdAt: { gte: oneMonthAgo } },
        ...(recentActiveMemberIds.length > 0 ? [{ id: { in: recentActiveMemberIds } }] : []),
      ];
    }

    if (memberType) {
      where.memberType = memberType;
    } else if (!keyword) {
      where.memberType = { not: 'COMBO' };
    }

    const maxLimit = limit && limit > 0 ? limit : 10000;

    const [members, total, totalAll, rankConfigs] = await Promise.all([
      this.prisma.member.findMany({
        where,
        orderBy: [{ createdAt: 'desc' }],
        take: maxLimit,
      }),
      this.prisma.member.count({
        where,
      }),
      this.prisma.member.count({
        where: { memberType: { not: 'COMBO' } },
      }),
      this.prisma.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      }),
    ]);

    // Batch optimize loyalty, topup frequency & last login events to avoid N+1 queries when loading thousands of members
    const memberIds = members.map((m) => m.id);
    const [distinctTx, topupStats, presenceEvents] = await Promise.all([
      memberIds.length > 0
        ? this.prisma.memberTransaction.findMany({
            where: { memberId: { in: memberIds } },
            select: { memberId: true },
            distinct: ['memberId'],
          })
        : Promise.resolve([]),
      memberIds.length > 0
        ? this.prisma.memberTransaction.groupBy({
            by: ['memberId'],
            where: {
              memberId: { in: memberIds },
              type: MemberTransactionType.TOPUP,
              amountDelta: { gt: 0 },
            },
            _count: { _all: true },
            _max: { createdAt: true },
          })
        : Promise.resolve([]),
      this.prisma.eventLog.findMany({
        where: { eventType: 'member.pc.presence' },
        orderBy: { createdAt: 'desc' },
        take: 5000,
      }),
    ]);

    const membersWithTx = new Set<string>();
    distinctTx.forEach((x) => membersWithTx.add(x.memberId));

    const topupCountByMember = new Map<string, number>();
    const lastTopupAtByMember = new Map<string, string>();
    for (const stat of topupStats) {
      topupCountByMember.set(stat.memberId, stat._count._all);
      if (stat._max.createdAt) {
        lastTopupAtByMember.set(stat.memberId, stat._max.createdAt.toISOString());
      }
    }

    const lastLoginByMember = new Map<string, string>();
    for (const ev of presenceEvents) {
      const payload = ev.payload as any;
      const mId = payload?.memberId;
      const isActive = payload?.isActive;
      if (mId && isActive === true && !lastLoginByMember.has(mId)) {
        lastLoginByMember.set(mId, ev.createdAt.toISOString());
      }
    }

    const items = await Promise.all(
      members.map(async (member) => {
        const rank = this.calculateRankName(Number(member.totalTopup), rankConfigs);
        let availablePoints = 0;
        if (membersWithTx.has(member.id)) {
          try {
            const loyalty = await this.buildLoyaltySnapshot(member.id, this.prisma);
            availablePoints = loyalty.availablePoints;
          } catch {
            availablePoints = 0;
          }
        }

        const lastLoginAt = lastLoginByMember.get(member.id) || null;

        return {
          ...this.toMemberItem(member, rank, availablePoints),
          lastLoginAt,
          topupCount: topupCountByMember.get(member.id) ?? 0,
          lastTopupAt: lastTopupAtByMember.get(member.id) ?? null,
        };
      }),
    );

    return {
      items,
      total,
      totalAll,
      serverTime: new Date().toISOString(),
    };
  }


  async selfRegister(payload: {
    username?: string;
    password?: string;
    fullName?: string;
    phone?: string;
    agentId?: string;
  }) {
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: '__CLIENT_ALLOW_SELF_REGISTER__' },
      select: { value: true },
    });
    if (setting && setting.value.trim().toLowerCase() === 'false') {
      throw new BadRequestException(
        'Quán hiện đang tắt tính năng tự đăng ký tài khoản tại máy trạm.',
      );
    }

    const rawUsername = (payload?.username ?? '').trim().toUpperCase();
    if (!/^[A-Z0-9_]{3,30}$/.test(rawUsername)) {
      throw new BadRequestException(
        'Tên đăng nhập từ 3-30 ký tự, chỉ gồm chữ cái không dấu, số hoặc dấu gạch dưới (_).',
      );
    }

    const password = (payload?.password ?? '').trim();
    if (password.length < 4) {
      throw new BadRequestException('Mật khẩu phải có ít nhất 4 ký tự.');
    }

    const fullName = (payload?.fullName ?? '').trim() || rawUsername;
    const phone = (payload?.phone ?? '').trim() || undefined;

    const created = await this.createMember({
      username: rawUsername,
      password,
      fullName,
      phone,
      balance: 0,
    } as CreateMemberDto);

    try {
      await this.prisma.eventLog.create({
        data: {
          source: 'CLIENT',
          eventType: 'member.self_registered',
          payload: {
            username: rawUsername,
            fullName,
            phone: phone ?? null,
            agentId: (payload?.agentId ?? '').trim() || null,
          },
        },
      });
    } catch {
      // Ignore audit log error
    }

    return created;
  }

  async createMember(payload: CreateMemberDto) {
    const normalizedUsername = payload.username?.trim().toUpperCase() ?? '';
    if (normalizedUsername.length < 1) {
      throw new BadRequestException('Tên đăng nhập phải có ít nhất 1 ký tự');
    }

    const existingMember = await this.prisma.member.findFirst({
      where: {
        username: {
          equals: normalizedUsername,
          mode: 'insensitive',
        },
      },
      select: { id: true },
    });
    if (existingMember) {
      throw new ConflictException('Tên đăng nhập đã tồn tại');
    }

    try {
      const passwordHash = payload.password
        ? await this.hashPassword(payload.password)
        : null;

      let newReferralCode = '';
      for (let i = 0; i < 5; i++) {
        newReferralCode = Math.random().toString(36).substring(2, 8).toUpperCase();
        const existingCode = await this.prisma.member.findUnique({ where: { referralCode: newReferralCode } });
        if (!existingCode) break;
      }

      let referrerId: string | null = null;
      if (payload.referredByCode) {
        const referrer = await this.prisma.member.findUnique({
          where: { referralCode: payload.referredByCode.toUpperCase() },
        });
        if (referrer) {
          referrerId = referrer.id;
        } else {
          throw new BadRequestException('Mã giới thiệu không hợp lệ');
        }
      }

      const [member, rankConfigs] = await this.prisma.$transaction(async (tx) => {
        const newMember = await tx.member.create({
          data: {
            username: normalizedUsername,
            fullName: payload.fullName ?? normalizedUsername,
            passwordHash,
            phone: payload.phone,
            identityNumber: payload.identityNumber,
            memberType: payload.memberType ?? 'REGULAR',
            referralCode: newReferralCode,
            referredById: referrerId,
          },
        });

        if (referrerId) {
          const loyaltySettings = await this.getLoyaltySettingsItem(tx);
          const rewardPoints = loyaltySettings.referralRewardPoints ?? 50;
          console.log(`[DEBUG] referrerId: ${referrerId}, rewardPoints: ${rewardPoints}, settings:`, loyaltySettings);
          if (rewardPoints > 0) {
            const rewardSeconds = rewardPoints * loyaltySettings.minutesPerPoint * 60;
            console.log(`[DEBUG] Creating transaction for ${referrerId} with rewardSeconds: ${rewardSeconds}`);
            await tx.memberTransaction.create({
              data: {
                memberId: referrerId,
                type: 'ADJUSTMENT',
                amountDelta: 0,
                playSecondsDelta: rewardSeconds,
                note: `REFERRAL_REWARD:${normalizedUsername}`,
                createdBy: LOYALTY_USAGE_CREATED_BY,
              },
            });
          }
        }

        const configs = await tx.loyaltyRankConfig.findMany({
          orderBy: { minTopup: 'desc' },
        });

        return [newMember, configs];
      });

      return this.toMemberItem(
        member,
        this.calculateRankName(Number(member.totalTopup), rankConfigs),
      );
    } catch (error) {
      if (error instanceof Prisma.PrismaClientKnownRequestError && error.code === 'P2002') {
        throw new ConflictException('Username da ton tai');
      }

      throw error;
    }
  }


  async login(payload: MemberLoginDto) {
    const username = payload.username.trim().toUpperCase();
    const password = payload.password;

    const member = await this.prisma.member.findFirst({
      where: {
        username: {
          equals: username,
          mode: 'insensitive',
        },
      },
    });

    if (!member) {
      throw new UnauthorizedException('Sai tài khoản hoặc mật khẩu');
    }

    if (!member.isActive) {
      throw new UnauthorizedException('Tài khoản hội viên đã bị khóa');
    }

    if (!member.passwordHash) {
      throw new UnauthorizedException('Tài khoản hội viên chưa cài mật khẩu');
    }

    const passwordResult = await this.verifyPassword(password, member.passwordHash);
    if (!passwordResult.ok) {
      throw new UnauthorizedException('Sai tài khoản hoặc mật khẩu');
    }

    if (passwordResult.needsRehash) {
      await this.rehashMemberPassword(member.id, password);
    }

    const normalizedAgentId = payload.agentId?.trim();
    const currentPc = normalizedAgentId
      ? await this.prisma.pc.findFirst({
        where: {
          agentId: {
            equals: normalizedAgentId,
            mode: 'insensitive',
          },
        },
        select: { id: true },
      })
      : null;
    const activeOnOtherPc = await this.findMemberActivePc(
      member.id,
      currentPc?.id,
    );
    if (activeOnOtherPc) {
      throw new ConflictException(
        this.buildMemberAlreadyInUseMessage(
          activeOnOtherPc.pcName,
          activeOnOtherPc.agentId,
        ),
      );
    }

    const isUsageAlreadyActiveOnCurrentPc = currentPc
      ? await this.isMemberUsageActiveOnPc(member.id, currentPc.id)
      : false;

    const [rankConfigs] = await Promise.all([
      this.prisma.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      }),
    ]);

    let hourlyRate = 12000;
    if (payload.agentId) {
      const pc = await this.prisma.pc.findUnique({
        where: { agentId: payload.agentId },
        include: { group: true },
      });
      if (pc) {
        const defaultGroup = await this.prisma.pcGroup.findFirst({
          where: { isDefault: true },
        });
        const baseRate = Number(
          pc.group?.memberHourlyRate ??
          pc.group?.hourlyRate ??
          defaultGroup?.memberHourlyRate ??
          defaultGroup?.hourlyRate ??
          12000,
        );
        // We need to call PcsService or duplicate the logic.
        // For simplicity, I'll duplicate the logic or inject PcsService if possible.
        // Actually, let's inject PcsService or move the logic to a shared utility.
        // But PcsService is already available in the app.
        // Since I cannot easily refactor everything now, I'll use a private method or duplicate.
        hourlyRate = await this.getEffectiveHourlyRate(baseRate);
      }
    }

    const upfrontLoginCharge = 0; // Members do not pay upfront charges
    const currentBalance = Number(member.balance);
    const isVip = member.memberType === 'VIP';
    const isCombo = member.memberType === 'COMBO';

    if (isCombo) {
      await assertComboWindowAllowed(this.prisma, member);
    }

    const rawPromoBalance = Number((member as any).promoBalance ?? 0);
    const effectivePromoBalance =
      member.usePromoPlayTime !== false ? rawPromoBalance : 0;
    let hasSufficientBalance = currentBalance > 0 || effectivePromoBalance > 0;

    if (isCombo && member.comboExpiresAt && new Date() <= member.comboExpiresAt) {
      if (member.isLimitedCombo) {
        hasSufficientBalance = member.playSeconds > 0 || currentBalance > 0;
      } else {
        hasSufficientBalance = true;
      }
    }

    if (
      !isVip &&
      !isUsageAlreadyActiveOnCurrentPc &&
      !hasSufficientBalance
    ) {
      if (isCombo && member.comboExpiresAt && new Date() > member.comboExpiresAt && currentBalance <= 0) {
        throw new BadRequestException('Tài khoản Combo đã hết hạn sử dụng.');
      }
      if (isCombo && member.isLimitedCombo && member.playSeconds <= 0 && currentBalance <= 0) {
        throw new BadRequestException('Tài khoản Combo đã hết thời lượng giới hạn.');
      }
      if (currentBalance <= 0 && rawPromoBalance > 0 && member.usePromoPlayTime === false) {
        throw new BadRequestException(
          'Tài khoản chính đã hết tiền (tài khoản đang tắt dùng tiền khuyến mãi). Vui lòng nạp thêm tiền.',
        );
      }
      throw new BadRequestException('Tài khoản đã hết tiền. Vui lòng nạp thêm tiền để đăng nhập.');
    }

    return {
      member: this.toMemberItem(
        member,
        this.calculateRankName(Number(member.totalTopup), rankConfigs),
      ),
      authenticatedAt: new Date().toISOString(),
      hourlyRate,
    };
  }


  async setMemberPresence(payload: SetMemberPresenceDto) {
    const agentId = payload.agentId.trim();
    const memberId = payload.memberId.trim();
    const isActive = payload.isActive;

    const [pc, member] = await Promise.all([
      this.prisma.pc.findUnique({
        where: { agentId },
      }),
      this.prisma.member.findUnique({
        where: { id: memberId },
      }),
    ]);

    if (!pc) {
      throw new NotFoundException('Khong tim thay may tram');
    }

    if (!member) {
      throw new NotFoundException('Không tìm thấy hội viên');
    }

    const username = payload.username?.trim() || member.username;
    const fullName = payload.fullName?.trim() || member.fullName;
    const previousStatus = pc.status;
    const nextStatus: PcStatus = isActive ? PcStatus.IN_USE : PcStatus.ONLINE;

    if (isActive) {
      const activeOnOtherPc = await this.findMemberActivePc(member.id, pc.id);
      if (activeOnOtherPc) {
        throw new ConflictException(
          this.buildMemberAlreadyInUseMessage(
            activeOnOtherPc.pcName,
            activeOnOtherPc.agentId,
          ),
        );
      }
    }

    let pricePerMinute = 0;
    let upfrontLoginCharge = 0;
    if (isActive) {
      const defaultGroup = await this.prisma.pcGroup.findFirst({
        where: { isDefault: true },
      });
      const group = pc.groupId
        ? await this.prisma.pcGroup.findUnique({ where: { id: pc.groupId } })
        : null;
      const baseRate = Number(
        group?.memberHourlyRate ??
        group?.hourlyRate ??
        defaultGroup?.memberHourlyRate ??
        defaultGroup?.hourlyRate ??
        12000,
      );
      const hourlyRate = await this.getEffectiveHourlyRate(baseRate);
      pricePerMinute = Number(hourlyRate) / 60;
      upfrontLoginCharge = 0; // Members do not pay upfront charges
      const currentBalance = Number(member.balance);
      const isVip = member.memberType === 'VIP';
      const isCombo = member.memberType === 'COMBO';

      if (isCombo) {
        await assertComboWindowAllowed(this.prisma, member);
      }

      let hasSufficientBalance = currentBalance > 0 || Number((member as any).promoBalance ?? 0) > 0;

      if (isCombo && member.comboExpiresAt && new Date() <= member.comboExpiresAt) {
        if (member.isLimitedCombo) {
          hasSufficientBalance = member.playSeconds > 0 || currentBalance > 0;
        } else {
          hasSufficientBalance = true;
        }
      }

      if (!isVip && !hasSufficientBalance) {
        if (isCombo && member.comboExpiresAt && new Date() > member.comboExpiresAt && currentBalance <= 0) {
          throw new BadRequestException('Tài khoản Combo đã hết hạn sử dụng.');
        }
        if (isCombo && member.isLimitedCombo && member.playSeconds <= 0 && currentBalance <= 0) {
          throw new BadRequestException('Tài khoản Combo đã hết thời lượng giới hạn.');
        }
        throw new BadRequestException('Số dư tài khoản không đủ.');
      }
    }

    await this.prisma.eventLog.create({
      data: {
        source: EventSource.CLIENT,
        eventType: 'member.pc.presence',
        pcId: pc.id,
        payload: {
          memberId: member.id,
          username,
          fullName,
          isActive,
          at: new Date().toISOString(),
        },
      },
    });

    if (isActive) {
      const existingActiveSession = payload.isResume
        ? await this.prisma.session.findFirst({
            where: { pcId: pc.id, status: 'ACTIVE' },
            orderBy: { startedAt: 'desc' },
          })
        : null;

      if (!existingActiveSession) {
        const staleActiveSessions = await this.prisma.session.findMany({
          where: { pcId: pc.id, status: 'ACTIVE' },
        });
        const cleanupAt = new Date();
        for (const staleSession of staleActiveSessions) {
          const durationSeconds = Math.max(
            0,
            Math.floor((cleanupAt.getTime() - staleSession.startedAt.getTime()) / 1000),
          );
          const billableMinutes = Math.max(0, Math.ceil(durationSeconds / 60));
          await this.prisma.session.update({
            where: { id: staleSession.id },
            data: {
              endedAt: cleanupAt,
              durationSeconds,
              billableMinutes,
              amount: staleSession.amount ?? 0,
              status: 'CLOSED',
              closedReason: 'SYSTEM',
            },
          });
        }

        if (upfrontLoginCharge > 0 && !payload.isResume) {
          const playSecondsGranted = Math.floor((upfrontLoginCharge / pricePerMinute) * 60);

          await this.prisma.member.update({
            where: { id: member.id },
            data: {
              balance: {
                decrement: upfrontLoginCharge,
              },
              playSeconds: {
                increment: playSecondsGranted,
              },
            },
          });

          await this.prisma.memberTransaction.create({
            data: {
              memberId: member.id,
              type: 'ADJUSTMENT',
              amountDelta: -upfrontLoginCharge,
              playSecondsDelta: playSecondsGranted,
              note: 'UPFRONT_LOGIN_CHARGE',
              createdBy: 'client.session',
            },
          });
        }

        if (!payload.isResume) {
          // Reset chat session messages for the new member session
          await this.prisma.supportMessage.deleteMany({
            where: { pcId: pc.id },
          });
          this.realtime.emitToAgent(pc.agentId, 'admin.support_cleared', {});
          this.realtime.emitToAll('client.support_cleared', { pcId: pc.id });
        }

        await this.prisma.session.create({
          data: {
            pcId: pc.id,
            status: 'ACTIVE',
            startedAt: new Date(),
            pricePerMinute,
          },
        });
      }

      // Update PC status to IN_USE
      await this.prisma.pc.update({
        where: { id: pc.id },
        data: { status: nextStatus },
      });
    } else {
      const activeSession = await this.prisma.session.findFirst({
        where: {
          pcId: pc.id,
          status: 'ACTIVE',
        },
        orderBy: { startedAt: 'desc' },
      });

      if (activeSession) {
        const endedAt = new Date();
        const durationSeconds = Math.max(
          0,
          Math.floor((endedAt.getTime() - activeSession.startedAt.getTime()) / 1000),
        );
        const billableMinutes = durationSeconds > 0 ? Math.max(1, Math.ceil(durationSeconds / 60)) : 0;
        const pricePerMinute = Number(activeSession.pricePerMinute ?? 0);
        const vipWalletRemaining =
          Math.max(0, Number(member.balance ?? 0)) +
          (member.usePromoPlayTime !== false
            ? Math.max(0, Number((member as any).promoBalance ?? 0))
            : 0);
        const hasVipPostpaidDebt =
          member.memberType === 'VIP' && vipWalletRemaining <= 0 && durationSeconds > 5;
        const amount = hasVipPostpaidDebt ? billableMinutes * pricePerMinute : 0;

        await this.prisma.session.update({
          where: { id: activeSession.id },
          data: {
            endedAt,
            durationSeconds,
            billableMinutes,
            amount,
            status: 'CLOSED',
            closedReason: 'ADMIN_LOCK',
          },
        });

        // Reset chat session messages when session ends
        await this.prisma.supportMessage.deleteMany({
          where: { pcId: pc.id },
        });
        this.realtime.emitToAgent(pc.agentId, 'admin.support_cleared', {});
        this.realtime.emitToAll('client.support_cleared', { pcId: pc.id });
      }

      // Update PC status to ONLINE (Sẵn sàng) on logout
      await this.prisma.pc.update({
        where: { id: pc.id },
        data: { status: nextStatus },
      });
    }

    if (previousStatus !== nextStatus || !isActive) {
      this.realtime.emitToAll('pc.status.changed', {
        pcId: pc.id,
        agentId: pc.agentId,
        previousStatus,
        status: nextStatus,
        at: new Date().toISOString(),
        sourceEvent: isActive
          ? 'member.presence.active'
          : 'member.presence.inactive',
      });
    }

    return {
      ok: true,
      agentId,
      pcId: pc.id,
      memberId: member.id,
      username,
      isActive,
      updatedAt: new Date().toISOString(),
    };
  }


  async setGuestPresence(payload: {
    agentId: string;
    isActive: boolean;
    displayName?: string;
    prepaidAmount?: number;
  }) {
    const agentId = payload.agentId.trim();
    const pc = await this.prisma.pc.findUnique({
      where: { agentId },
    });

    if (!pc) {
      throw new NotFoundException('Khong tim thay may tram');
    }

    const previousStatus = pc.status;
    const nextStatus: PcStatus = payload.isActive ? PcStatus.IN_USE : PcStatus.ONLINE;

    if (!payload.isActive) {
      const activeSession = await this.prisma.session.findFirst({
        where: {
          pcId: pc.id,
          status: 'ACTIVE',
        },
        orderBy: { startedAt: 'desc' },
      });

      if (activeSession) {
        const endedAt = new Date();
        const durationSeconds = Math.max(
          0,
          Math.floor((endedAt.getTime() - activeSession.startedAt.getTime()) / 1000),
        );
        const billableMinutes = Math.max(1, Math.ceil(durationSeconds / 60));
        const pricePerMinute = Number(activeSession.pricePerMinute ?? 0);
        let amount = billableMinutes * pricePerMinute;

        // Kiểm tra presence gần nhất trên cả 3 loại
        const latestPresence = await this.prisma.eventLog.findFirst({
          where: {
            pcId: pc.id,
            eventType: {
              in: ['member.pc.presence', 'guest.pc.presence', 'admin.pc.presence'],
            },
          },
          orderBy: { createdAt: 'desc' },
        });
        const latestPayloadObj =
          latestPresence?.payload &&
          typeof latestPresence.payload === 'object' &&
          !Array.isArray(latestPresence.payload)
            ? (latestPresence.payload as Record<string, unknown>)
            : null;
        const isLatestActive = latestPayloadObj?.isActive === true;

        if (isLatestActive && latestPresence?.eventType === 'admin.pc.presence') {
          amount = 0;
        } else if (isLatestActive && latestPresence?.eventType === 'member.pc.presence') {
          const mId = typeof latestPayloadObj?.memberId === 'string' ? latestPayloadObj.memberId : null;
          const m = mId
            ? await this.prisma.member.findUnique({ where: { id: mId }, select: { memberType: true } })
            : null;
          if (!m || m.memberType !== 'VIP') {
            amount = 0;
          }
        } else if (isLatestActive && latestPresence?.eventType === 'guest.pc.presence') {
          const guestPrepaidAmount = Number(latestPayloadObj?.prepaidAmount || 0);
          if (guestPrepaidAmount > 0) {
            amount = Math.max(amount, guestPrepaidAmount);
          }
        }

        await this.prisma.session.update({
          where: { id: activeSession.id },
          data: {
            endedAt,
            durationSeconds,
            billableMinutes,
            amount,
            status: 'CLOSED',
            closedReason: 'SYSTEM',
          },
        });

        // Xóa support messages của phiên cũ
        await this.prisma.supportMessage.deleteMany({
          where: { pcId: pc.id },
        });
        this.realtime.emitToAgent(pc.agentId, 'admin.support_cleared', {});
        this.realtime.emitToAll('client.support_cleared', { pcId: pc.id });
      }

      // Cập nhật trạng thái máy về ONLINE (Sẵn sàng)
      await this.prisma.pc.update({
        where: { id: pc.id },
        data: { status: nextStatus },
      });
    }

    await this.prisma.eventLog.create({
      data: {
        source: EventSource.CLIENT,
        eventType: 'guest.pc.presence',
        pcId: pc.id,
        payload: {
          isActive: payload.isActive,
          displayName: payload.displayName || 'Khách vãng lai',
          prepaidAmount: payload.isActive ? (payload.prepaidAmount || 0) : 0,
          at: new Date().toISOString(),
        },
      },
    });

    if (previousStatus !== nextStatus || !payload.isActive) {
      this.realtime.emitToAll('pc.status.changed', {
        pcId: pc.id,
        agentId: pc.agentId,
        previousStatus,
        status: nextStatus,
        at: new Date().toISOString(),
        sourceEvent: payload.isActive
          ? 'guest.presence.active'
          : 'guest.presence.inactive',
      });
    }

    return { ok: true };
  }


  async setAdminPresence(payload: SetAdminPresenceDto) {
    const agentId = payload.agentId.trim();
    const isActive = payload.isActive;
    const pc = await this.prisma.pc.findUnique({
      where: { agentId },
    });

    if (!pc) {
      throw new NotFoundException('Khong tim thay may tram');
    }

    const username = payload.username?.trim() || 'Admin';
    const fullName = payload.fullName?.trim() || username;
    const previousStatus = pc.status;
    const nextStatus: PcStatus = isActive ? PcStatus.IN_USE : PcStatus.ONLINE;

    await this.prisma.eventLog.create({
      data: {
        source: EventSource.CLIENT,
        eventType: 'admin.pc.presence',
        pcId: pc.id,
        payload: {
          isActive,
          username,
          fullName,
          at: new Date().toISOString(),
        },
      },
    });

    // Do not close active session here so the admin can still view and pay the unpaid session.
    // if (isActive) {
    //   await this.prisma.session.updateMany({
    //     where: { pcId: pc.id, status: 'ACTIVE' },
    //     data: {
    //       endedAt: new Date(),
    //       status: 'CLOSED',
    //       closedReason: 'SYSTEM',
    //     },
    //   });
    // }

    if (previousStatus !== nextStatus || !isActive) {
      await this.prisma.pc.update({
        where: { id: pc.id },
        data: { status: nextStatus },
      });

      this.realtime.emitToAll('pc.status.changed', {
        pcId: pc.id,
        agentId: pc.agentId,
        previousStatus,
        status: nextStatus,
        at: new Date().toISOString(),
        sourceEvent: isActive
          ? 'admin.presence.active'
          : 'admin.presence.inactive',
      });
    }

    return {
      ok: true,
      agentId,
      pcId: pc.id,
      username,
      isActive,
      updatedAt: new Date().toISOString(),
    };
  }


  async updateMember(memberId: string, payload: UpdateMemberDto) {
    const result = await this.prisma.$transaction(async (tx) => {
      const existing = await tx.member.findUnique({ where: { id: memberId } });
      if (!existing) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const data: Prisma.MemberUpdateInput = {};
      if (payload.fullName !== undefined) {
        data.fullName = payload.fullName;
      }

      if (payload.phone !== undefined) {
        data.phone = payload.phone || null;
      }

      if (payload.identityNumber !== undefined) {
        data.identityNumber = payload.identityNumber || null;
      }

      if (payload.memberType !== undefined) {
        data.memberType = payload.memberType;
      }

      if (payload.password !== undefined) {
        if (!payload.password.trim()) {
          throw new BadRequestException('Mat khau khong hop le');
        }

        data.passwordHash = await this.hashPassword(payload.password);
      }

      if (payload.isActive !== undefined) {
        data.isActive = payload.isActive;
      }

      const balanceValue =
        payload.balance !== undefined ? this.roundMoneyZeroAllowed(payload.balance) : null;
      const totalTopupValue =
        payload.totalTopup !== undefined ? this.roundMoneyZeroAllowed(payload.totalTopup) : null;
      const playSecondsValue =
        payload.playHours !== undefined
          ? Math.max(0, Math.round(payload.playHours * 3600))
          : null;

      if (balanceValue !== null) {
        data.balance = balanceValue;
      }

      if (totalTopupValue !== null) {
        data.totalTopup = totalTopupValue;
      }

      if (playSecondsValue !== null) {
        data.playSeconds = playSecondsValue;
      }

      const hasProfileChanges = Object.keys(data).length > 0;
      let updated = existing;
      if (hasProfileChanges) {
        updated = await tx.member.update({
          where: { id: memberId },
          data,
        });
      }

      const oldBalance = Number(existing.balance);
      const newBalance = Number(updated.balance);
      const amountDelta = this.roundMoneyAllowZero(newBalance - oldBalance);
      const playSecondsDelta = updated.playSeconds - existing.playSeconds;

      if (amountDelta !== 0 || playSecondsDelta !== 0) {
        await tx.memberTransaction.create({
          data: {
            memberId: existing.id,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta,
            playSecondsDelta,
            note: payload.note ?? 'Cap nhat thong tin hoi vien',
            createdBy: payload.updatedBy?.trim() || 'admin.desktop',
          },
        });
      }

      if (amountDelta !== 0) {
        await tx.eventLog.create({
          data: {
            source: EventSource.ADMIN,
            eventType: 'member.balance.adjusted',
            pcId: null,
            payload: {
              memberId: existing.id,
              username: existing.username,
              amountDelta,
              note: payload.note ?? 'Cập nhật số dư hội viên',
              createdBy: payload.updatedBy?.trim() || 'admin.desktop',
              at: new Date().toISOString(),
            },
          },
        });
      }

      const configs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });

      // Handle availablePoints adjustment
      if (payload.availablePoints !== undefined) {
        const loyalty = await this.buildLoyaltySnapshot(memberId, tx);
        const loyaltySettings = await this.getLoyaltySettingsItem(tx);
        const earnSecondsPerPoint = loyaltySettings.minutesPerPoint * 60;
        const spendSecondsPerPoint = loyaltySettings.pointsToMinutes * 60;
        const pointsDiff = payload.availablePoints - loyalty.availablePoints;
        if (pointsDiff !== 0) {
          if (pointsDiff > 0) {
            // Add points by adding a "pseudo-usage" transaction (earning)
            const secondsToAdd = pointsDiff * earnSecondsPerPoint;
            await tx.memberTransaction.create({
              data: {
                memberId,
                type: MemberTransactionType.ADJUSTMENT,
                amountDelta: 0,
                playSecondsDelta: -secondsToAdd,
                note: `Admin điều chỉnh tăng ${pointsDiff} điểm`,
                createdBy: LOYALTY_USAGE_CREATED_BY,
              },
            });
          } else {
            // Subtract points by adding a "pseudo-redemption" transaction
            const pointsToSubtract = Math.abs(pointsDiff);
            const secondsToRedeem = pointsToSubtract * spendSecondsPerPoint;
            await tx.memberTransaction.create({
              data: {
                memberId,
                type: MemberTransactionType.ADJUSTMENT,
                amountDelta: 0,
                playSecondsDelta: secondsToRedeem,
                note: `${LOYALTY_REDEEM_NOTE_PREFIX}: Admin điều chỉnh giảm ${pointsToSubtract} điểm`,
                createdBy: LOYALTY_REDEEM_CREATED_BY,
              },
            });
          }
        }
      }

      // Re-fetch member if points were adjusted or profile changed
      const finalMember = await tx.member.findUnique({ where: { id: memberId } });
      const finalLoyalty = await this.buildLoyaltySnapshot(memberId, tx);

      return {
        member: this.toMemberItem(
          finalMember!,
          this.calculateRankName(Number(finalMember!.totalTopup), configs),
          finalLoyalty.availablePoints,
        ),
        amountDelta,
      };
    });

    await this.emitMemberAccountChanged(
      result.member,
      'UPDATE_MEMBER',
      payload.updatedBy?.trim() || 'admin.desktop',
    );
    this.realtime.emitToAll('finance.changed', {
      reason: 'UPDATE_MEMBER',
      memberId: result.member.id,
      amountDelta: result.amountDelta,
    });

    return { member: result.member };
  }


  async deleteMember(memberId: string) {
    const member = await this.prisma.member.findUnique({
      where: { id: memberId },
    });

    if (!member) {
      throw new NotFoundException('Không tìm thấy hội viên');
    }

    if (member.memberType === 'VIP') {
      throw new BadRequestException('Hội viên VIP không được phép xóa');
    }

    const balanceNum = Number(member.balance);
    if (balanceNum >= 1000) {
      throw new BadRequestException('Chỉ được xóa hội viên có số dư dưới 1,000 VND');
    }

    const activePc = await this.findMemberActivePc(member.id);
    if (activePc) {
      throw new BadRequestException(`Không thể xóa hội viên đang sử dụng máy trạm: ${activePc.pcName}`);
    }

    await this.prisma.member.delete({
      where: { id: memberId },
    });

    return { ok: true };
  }


  private async ensureNoActiveGuestSession(pcId: string) {
    const activeSession = await this.prisma.session.findFirst({
      where: { pcId, status: 'ACTIVE' },
    });
    if (!activeSession) return;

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

    if (latestPresence?.eventType === 'guest.pc.presence') {
      const payload = latestPresence.payload as Record<string, unknown>;
      if (payload?.isActive === true) {
        throw new BadRequestException('Máy đang có khách chưa thanh toán, vui lòng chờ thu ngân xử lý.');
      }
    }
  }


  async getMemberAvatars(memberId: string) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) throw new NotFoundException("Member not found");
    const ranks = await this.prisma.loyaltyRankConfig.findMany({ orderBy: { minTopup: "asc" } });
    let rankIndex = 0;
    for (let i = 0; i < ranks.length; i++) {
      if (Number(member.totalTopup) >= Number(ranks[i].minTopup)) rankIndex = i;
    }
    const maxUnlocked = Math.min(10, rankIndex + 1);
    const availableAvatars = [];
    const styles = [
      { id: "", count: 10 },
      { id: "_bottts", count: 10 },
      { id: "_micah", count: 10 },
      { id: "_adventurer-neutral", count: 10 },
      { id: "_roblox", count: 10 },
      { id: "_tutien", count: 3 },
      { id: "_wukong", count: 2 },
      { id: "_starcraft", count: 2 },
      { id: "_mecha", count: 2 },
      { id: "_cute", count: 5 },
      { id: "_3d", count: 5 },
      { id: "_cartoon", count: 5 },
      { id: "_superhero", count: 3 },
      { id: "_demon", count: 3 },
      { id: "_angel", count: 3 },
      { id: "_ghost", count: 3 },
      { id: "_dragonball", count: 3 }
    ];
    for (const style of styles) {
      const unlockCount = Math.min(style.count, rankIndex + 1);
      for (let i = 1; i <= unlockCount; i++) {
        availableAvatars.push(`avatar${style.id}_${i}.png`);
      }
    }
    return { currentAvatarId: member.avatarId || 'avatar_1.png', availableAvatars };
  }


  async updateMemberAvatar(memberId: string, avatarId: string) {
    await this.prisma.member.update({ where: { id: memberId }, data: { avatarId } });
    return { success: true, avatarId };
  }


  async getMemberWallpapers(memberId: string) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) throw new NotFoundException("Member not found");

    const availableWallpapers = [
      'wp_cyberpunk.png',
      'wp_anime.png',
    ];

    return {
      currentWallpaperId: (member as any).wallpaperId || 'wp_cyberpunk.png',
      availableWallpapers,
    };
  }


  async updateMemberWallpaper(memberId: string, wallpaperId: string) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) throw new NotFoundException("Member not found");

    await this.prisma.member.update({
      where: { id: memberId },
      data: { wallpaperId } as any,
    });

    const rankConfigs = await this.prisma.loyaltyRankConfig.findMany({
      orderBy: { minTopup: 'desc' },
    });
    const updatedMember = await this.prisma.member.findUnique({ where: { id: memberId } });
    const memberItem = this.toMemberItem(updatedMember!, this.calculateRankName(Number(updatedMember!.totalTopup), rankConfigs));
    await this.emitMemberAccountChanged(memberItem, 'UPDATE_WALLPAPER', 'client');

    return { success: true };
  }


  async saveCloudSyncFile(memberId: string, file: Express.Multer.File) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) throw new NotFoundException("Member not found");
    if (!file) throw new BadRequestException("No file provided");

    const uploadDir = path.join(process.cwd(), 'uploads', 'cloud-saves');
    if (!fs.existsSync(uploadDir)) {
      fs.mkdirSync(uploadDir, { recursive: true });
    }

    const filePath = path.join(uploadDir, `${memberId}.zip`);
    fs.writeFileSync(filePath, file.buffer);

    return { success: true };
  }


  async serveCloudSyncFile(memberId: string, res: Response) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) throw new NotFoundException("Member not found");

    const uploadDir = path.join(process.cwd(), 'uploads', 'cloud-saves');
    const filePath = path.join(uploadDir, `${memberId}.zip`);

    if (!fs.existsSync(filePath)) {
      throw new NotFoundException("Cloud save not found");
    }

    res.download(filePath, `CloudSave_${member.username}.zip`);
  }


  async purgeInactiveMembers(dto?: CleanupInactiveMembersDto) {
    const inactiveMonths =
      dto?.inactiveMonths !== undefined && dto.inactiveMonths >= 1
        ? Math.floor(dto.inactiveMonths)
        : 6;
    const maxBalance =
      dto?.maxBalance !== undefined && dto.maxBalance >= 0
        ? Number(dto.maxBalance)
        : 500;
    const maxTotalTopup =
      dto?.maxTotalTopup !== undefined && dto.maxTotalTopup >= 0
        ? Number(dto.maxTotalTopup)
        : 100000;

    const cutoffDate = new Date(Date.now() - inactiveMonths * 30 * 24 * 60 * 60 * 1000);

    const recentEvents = await this.prisma.eventLog.findMany({
      where: { eventType: 'member.pc.presence', createdAt: { gte: cutoffDate } },
      select: { payload: true },
      take: 10000,
    });
    const recentMemberIds = new Set<string>();
    for (const ev of recentEvents) {
      const p = ev.payload as any;
      if (p?.memberId && typeof p.memberId === 'string') {
        recentMemberIds.add(p.memberId);
      }
    }

    const allMembers = await this.prisma.member.findMany({
      where: { memberType: { not: 'COMBO' } },
      select: {
        id: true,
        username: true,
        balance: true,
        totalTopup: true,
        createdAt: true,
      },
    });

    const toRemoveIds: string[] = [];
    for (const m of allMembers) {
      const hasRecentLogin =
        recentMemberIds.has(m.id) ||
        (m.createdAt && m.createdAt >= cutoffDate);
      const lowBalance = Number(m.balance) < maxBalance;
      const lowTopup = Number(m.totalTopup) < maxTotalTopup;

      if (!hasRecentLogin && lowBalance && lowTopup) {
        toRemoveIds.push(m.id);
      }
    }

    if (toRemoveIds.length > 0) {
      await this.prisma.member.updateMany({
        where: { referredById: { in: toRemoveIds } },
        data: { referredById: null },
      });

      await this.prisma.member.deleteMany({
        where: { id: { in: toRemoveIds } },
      });
    }

    const remainingCount = await this.prisma.member.count({
      where: { memberType: { not: 'COMBO' } },
    });

    return {
      success: true,
      purgedCount: toRemoveIds.length,
      remainingCount,
      message: `Đã dọn dẹp thành công ${toRemoveIds.length} hội viên không đăng nhập trong ${inactiveMonths} tháng, số dư < ${maxBalance.toLocaleString('vi-VN')}đ và tổng nạp < ${maxTotalTopup.toLocaleString('vi-VN')}đ. Hệ thống hiện còn lại ${remainingCount} hội viên.`,
    };
  }


  private async hashPassword(rawPassword: string): Promise<string> {
    return bcrypt.hash(rawPassword, MEMBER_PASSWORD_BCRYPT_ROUNDS);
  }


    private async verifyPassword(
    rawPassword: string,
    storedHash: string,
  ): Promise<{ ok: boolean; needsRehash: boolean }> {
    if (this.isBcryptHash(storedHash)) {
      return {
        ok: await bcrypt.compare(rawPassword, storedHash),
        needsRehash: false,
      };
    }

    if (this.hashLegacyPassword(rawPassword) === storedHash) {
      return { ok: true, needsRehash: true };
    }

    return { ok: false, needsRehash: false };
  }




  private async rehashMemberPassword(
    memberId: string,
    rawPassword: string,
  ): Promise<void> {
    try {
      await this.prisma.member.update({
        where: { id: memberId },
        data: { passwordHash: await this.hashPassword(rawPassword) },
      });
    } catch {
      // Login already succeeded. A best-effort rehash failure should not block use.
    }
  }


  private isBcryptHash(value: string): boolean {
    return /^\$2[aby]\$\d{2}\$/.test(value);
  }


  private hashLegacyPassword(rawPassword: string): string {
    const salt =
      this.configService.get<string>('MEMBER_PASSWORD_SALT') ??
      'servermanagerbilling-default-salt';

    return createHash('sha256').update(`${salt}:${rawPassword}`).digest('hex');
  }


    private async findMemberActivePc(
    memberId: string,
    excludePcId?: string,
  ): Promise<{ pcId: string; pcName: string; agentId: string } | null> {
    return findMemberActivePc(this.prisma, memberId, excludePcId);
  }




  private extractActiveMemberId(
    payload?: Prisma.JsonValue | null,
  ): string | null {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return null;
    }

    const value = payload as Record<string, unknown>;
    if (value.isActive !== true) {
      return null;
    }

    if (typeof value.memberId !== 'string') {
      return null;
    }

    const memberId = value.memberId.trim();
    return memberId.length > 0 ? memberId : null;
  }


  private async isMemberUsageActiveOnPc(
    memberId: string,
    pcId: string,
  ): Promise<boolean> {
    const [activeSession, latestPresence] = await Promise.all([
      this.prisma.session.findFirst({
        where: {
          pcId,
          status: 'ACTIVE',
        },
        select: {
          id: true,
        },
      }),
      this.prisma.eventLog.findFirst({
        where: {
          pcId,
          eventType: 'member.pc.presence',
        },
        orderBy: {
          createdAt: 'desc',
        },
        select: {
          payload: true,
        },
      }),
    ]);

    if (!activeSession) {
      return false;
    }

    const activeMemberId = this.extractActiveMemberId(latestPresence?.payload);
    return activeMemberId === memberId;
  }


  private computeUpfrontLoginCharge(hourlyRate: number, minimumCharge: number): number {
    if (!Number.isFinite(hourlyRate) || hourlyRate <= 0) {
      return minimumCharge;
    }

    const oneMinuteCharge = Number((hourlyRate / 60).toFixed(2));
    return Math.max(oneMinuteCharge, minimumCharge);
  }


  private buildMemberAlreadyInUseMessage(pcName: string, agentId: string): string {
    return `Tai khoan dang duoc su dung tren may ${pcName} (${agentId}). Vui long dang xuat o may do truoc.`;
  }


  private async emitMemberAccountChanged(
    member: ReturnType<MembersService['toMemberItem']>,
    reason: string,
    changedBy: string,
  ): Promise<void> {
    const activePc = await this.findMemberActivePc(member.id);
    if (!activePc) {
      return;
    }

    this.realtime.emitToAgent(activePc.agentId, 'member.account.changed', {
      memberId: member.id,
      reason,
      changedBy,
      at: new Date().toISOString(),
      member: {
        id: member.id,
        username: member.username,
        balance: member.balance,
        promoBalance: Number((member as any).promoBalance ?? 0),
        playSeconds: member.playSeconds,
        rank: member.rank,
        memberType: member.memberType,
        usePromoPlayTime: member.usePromoPlayTime,
        avatarId: member.avatarId ?? null,
        comboExpiresAt: member.comboExpiresAt ?? null,
        isActive: member.isActive,
      },
    });

    this.realtime.emitToAll('pc.status.changed', {
      pcId: activePc.pcId,
      agentId: activePc.agentId,
      previousStatus: PcStatus.IN_USE,
      status: PcStatus.IN_USE,
      at: new Date().toISOString(),
      sourceEvent: reason,
    });
  }


  private toMemberItem(member: Member, rankName?: string, availablePoints?: number) {
    let effectivePlaySeconds = member.playSeconds;
    if (member.memberType === 'COMBO' && !member.isLimitedCombo) {
      // Fake a huge amount of seconds for unlimited combos so the client does not auto-lock immediately
      effectivePlaySeconds = 999999999;
    }

    return {
      id: member.id,
      username: (member.username || '').toUpperCase(),
      fullName: member.fullName,
      plainPassword: member.memberType === 'COMBO' ? (member.plainPassword ?? null) : null,
      phone: member.phone,
      identityNumber: member.identityNumber,
      hasPassword: Boolean(member.passwordHash),
      balance: Number(member.balance),
      promoBalance: Number((member as any).promoBalance ?? 0),
      playSeconds: effectivePlaySeconds,
      playHours: Number((effectivePlaySeconds / 3600).toFixed(2)),
      totalTopup: Number(member.totalTopup),
      rank: rankName || 'N/A',
      availablePoints: availablePoints ?? 0,
      memberType: member.memberType ?? 'REGULAR',
      usePromoPlayTime: member.usePromoPlayTime ?? true,
      avatarId: member.avatarId,
      wallpaperId: (member as any).wallpaperId,
      referralCode: member.referralCode,
      isActive: member.isActive,
      comboExpiresAt: member.comboExpiresAt ? member.comboExpiresAt.toISOString() : null,
      createdAt: member.createdAt.toISOString(),
      updatedAt: member.updatedAt.toISOString(),
    };
  }


  private calculateRankName(
    totalTopup: number,
    configs: { rankName: string; minTopup: Prisma.Decimal }[],
  ): string {
    if (configs.length === 0) return 'Sắt 1';
    const sorted = [...configs].sort((a, b) => Number(b.minTopup) - Number(a.minTopup));
    const matched = sorted.find((c) => totalTopup >= Number(c.minTopup));
    return matched?.rankName || 'Sắt 1';
  }


  private roundMoney(value: number): number {
    if (!Number.isFinite(value) || value <= 0) {
      throw new BadRequestException('Gia tri tien khong hop le');
    }

    return Math.round(value * 100) / 100;
  }


  private getDefaultRatePerHour(): number {
    const raw = Number(this.configService.get<string>('MEMBER_PLAY_HOUR_PRICE') ?? '15000');
    if (!Number.isFinite(raw) || raw <= 0) {
      return 15000;
    }

    return raw;
  }


  async getEffectiveHourlyRate(baseRate: number): Promise<number> {
    const now = new Date();
    // Use Vietnam timezone to ensure promotion schedules are correct regardless of server timezone
    const vnFormatter = new Intl.DateTimeFormat('en-US', {
      timeZone: 'Asia/Ho_Chi_Minh',
      weekday: 'short',
      hour: '2-digit',
      minute: '2-digit',
      hour12: false,
    });
    const parts = vnFormatter.formatToParts(now);
    const weekdayStr = parts.find(p => p.type === 'weekday')?.value ?? '';
    const hourStr = parts.find(p => p.type === 'hour')?.value ?? '00';
    const minuteStr = parts.find(p => p.type === 'minute')?.value ?? '00';
    const weekdayMap: Record<string, number> = { Sun: 0, Mon: 1, Tue: 2, Wed: 3, Thu: 4, Fri: 5, Sat: 6 };
    const day = weekdayMap[weekdayStr] ?? now.getDay();
    const currentTime = hourStr + ':' + minuteStr;

    const promotions = await this.prisma.timeBasedPromotion.findMany({
      where: { isActive: true },
    });

    let bestDiscount = 0;
    for (const promo of promotions) {
      if (promo.daysOfWeek.includes(day)) {
        if (currentTime >= promo.startTime && currentTime <= promo.endTime) {
          const discount = Number(promo.discountPercent);
          if (discount > bestDiscount) {
            bestDiscount = discount;
          }
        }
      }
    }

    if (bestDiscount > 0) {
      const discounted = baseRate * (1 - bestDiscount / 100);
      return Math.round(discounted);
    }

    return baseRate;
  }

}
