import {
  BadRequestException,
  ConflictException,
  Injectable,
  NotFoundException,
  UnauthorizedException,
} from '@nestjs/common';
import * as fs from 'fs';
import * as path from 'path';
import * as os from 'os';
import { execSync } from 'child_process';
import { Response } from 'express';
import { ConfigService } from '@nestjs/config';
import {
  EventSource,
  Member,
  MemberTransaction,
  MemberTransactionType,
  PcStatus,
  Prisma,
} from '@prisma/client';
import * as bcrypt from 'bcrypt';
import { createHash, randomBytes } from 'crypto';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';
import { assertComboWindowAllowed } from '../combos/combo-window.util';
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
import { PushNotificationsService } from '../push-notifications/push-notifications.service';
import { PcsService } from '../pcs/pcs.service';

const LOYALTY_CONFIG_KEY = '__LOYALTY_MEMBER_POINTS__';
const LOYALTY_MINUTES_PER_POINT = 15;
const LOYALTY_POINTS_TO_MINUTES = 1;
const LOYALTY_MINUTES_PER_POINT_SETTING_KEY = '__LOYALTY_MINUTES_PER_POINT__';
const LOYALTY_LOWEST_RANK_MINUTES_PER_POINT_SETTING_KEY = '__LOYALTY_LOWEST_RANK_MINUTES_PER_POINT__';
const LOYALTY_POINTS_TO_MINUTES_SETTING_KEY = '__LOYALTY_POINTS_TO_MINUTES__';
const LOYALTY_HORSE_RACE_MIN_TOPUP_KEY = '__LOYALTY_HORSE_RACE_MIN_TOPUP__';
const LOYALTY_REFERRAL_REWARD_POINTS_KEY = '__LOYALTY_REFERRAL_REWARD_POINTS__';
const LOYALTY_WEEKDAY_MULTIPLIER_SETTING_KEY = '__LOYALTY_WEEKDAY_MULTIPLIER__';
const LOYALTY_WEEKEND_MULTIPLIER_SETTING_KEY = '__LOYALTY_WEEKEND_MULTIPLIER__';
const LOYALTY_USAGE_CREATED_BY = 'client.session.loyalty';
const LOYALTY_REDEEM_CREATED_BY = 'client.loyalty';
const LOYALTY_REDEEM_NOTE_PREFIX = 'LOYALTY_REDEEM';
const LOYALTY_PET_REWARD_NOTE_PREFIX = 'PET_REWARD';
const LOYALTY_PET_SPEND_NOTE_PREFIX = `${LOYALTY_REDEEM_NOTE_PREFIX}_PET`;
const LOYALTY_SPIN_CONFIG_KEY = '__LOYALTY_SPIN_CONFIG__';
const HORSE_RACE_CONFIG_KEY = '__HORSE_RACE_CONFIG__';
const LUCKY_ENVELOPE_CONFIG_KEY = '__LUCKY_ENVELOPE_CONFIG__';
const LUCKY_ENVELOPE_NOTE_PREFIX = `${LOYALTY_REDEEM_NOTE_PREFIX}_LUCKY_ENVELOPE`;
const DEFAULT_LUCKY_ENVELOPE_SETTINGS = {
  enabled: false,
  startDate: undefined as string | undefined,
  endDate: undefined as string | undefined,
  pointCost: 10,
  minMinutes: 60,
  maxMinutes: 360,
  maxClaims: 0,
};
const TET_BLESSING_MESSAGES = [
  'Chúc mừng năm mới! Vạn sự như ý - Tỉ sự như mơ!',
  'Khai xuân đắc lộc! Mã đáo thành công!',
  'Tấn tài tấn lộc - Công danh rạng rỡ!',
  'Xuân an khang - Đắc lộc toàn niên!',
  'Năm mới phát tài - Chơi game bất bại!',
  'Cung chúc tân xuân - An khang thịnh vượng!',
  'Năm mới bình an - Đón ngàn tài lộc!',
];
const LOYALTY_DAILY_CHECKIN_TIME_ZONE = 'Asia/Ho_Chi_Minh';
const LOYALTY_DAILY_CHECKIN_POINTS = 1;
const LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS = 7;
const LOYALTY_DAILY_CHECKIN_BONUS_POINTS = 3;
const LOYALTY_DAILY_CHECKIN_CREATED_BY = 'client.loyalty.checkin';
const LOYALTY_DAILY_CHECKIN_NOTE_PREFIX = 'LOYALTY_DAILY_CHECKIN';
const CLIENT_MEMBER_WITHDRAW_ENABLED_KEY = '__CLIENT_MEMBER_WITHDRAW_ENABLED__';
const DEFAULT_MEMBER_WITHDRAW_ENABLED = true;
const CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY = '__CLIENT_MEMBER_TOPUP_REQUEST_ENABLED__';
const DEFAULT_MEMBER_TOPUP_REQUEST_ENABLED = true;
const MEMBER_WITHDRAW_REQUEST_EVENT_TYPE = 'member.withdraw.requested';
const MEMBER_TOPUP_REQUEST_EVENT_TYPE = 'member.topup.requested';
const MEMBER_PASSWORD_BCRYPT_ROUNDS = 10;
const ACTIVE_PRESENCE_EVENT_TYPES = [
  'member.pc.presence',
  'guest.pc.presence',
  'admin.pc.presence',
] as const;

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

type SpinPrizeItem = {
  minutes: number;
  chance: number;
  label: string;
};

const DEFAULT_SPIN_PRIZE_TABLE: ReadonlyArray<SpinPrizeItem> = [
  { minutes: 0, chance: 28, label: '0p' },
  { minutes: 1, chance: 18, label: '1p' },
  { minutes: 2, chance: 15, label: '2p' },
  { minutes: 4, chance: 12, label: '4p' },
  { minutes: 6, chance: 10, label: '6p' },
  { minutes: 8, chance: 7, label: '8p' },
  { minutes: 10, chance: 5, label: '10p' },
  { minutes: 15, chance: 3, label: '15p' },
  { minutes: 20, chance: 1.5, label: '20p' },
  { minutes: 30, chance: 0.5, label: '30p' },
];

type HorseRaceSettings = {
  top1Multiplier: number;
  top2Multiplier: number;
  top3Multiplier: number;
};

const DEFAULT_HORSE_RACE_SETTINGS: HorseRaceSettings = {
  top1Multiplier: 3.0,
  top2Multiplier: 2.25,
  top3Multiplier: 1.5,
};

const DAILY_MISSIONS_CONFIG = [
  {
    id: 'play_2h',
    name: 'Chơi đủ 2 giờ',
    description: 'Tích lũy 120 phút chơi game hôm nay',
    icon: '🎮',
    targetValue: 120,
    rewardPoints: 2,
  },
  {
    id: 'daily_checkin',
    name: 'Điểm danh hàng ngày',
    description: 'Thực hiện điểm danh trong mục Điểm tích lũy',
    icon: '📅',
    targetValue: 1,
    rewardPoints: 1,
  },
  {
    id: 'lucky_spin',
    name: 'Quay thưởng 1 lần',
    description: 'Thử vận may với Vòng quay may mắn',
    icon: '🎡',
    targetValue: 1,
    rewardPoints: 1,
  },
] as const;

@Injectable()

export class MembersService {
  private static readonly spinLockByMemberId = new Map<string, number>();

  constructor(
    private readonly prisma: PrismaService,
    private readonly configService: ConfigService,
    private readonly realtime: RealtimeService,
    private readonly pushNotificationsService: PushNotificationsService,
    private readonly pcsService: PcsService,
  ) { }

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

    let hasSufficientBalance = currentBalance > 0;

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
      throw new BadRequestException('Số dư tài khoản không đủ.');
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

      let hasSufficientBalance = currentBalance > 0;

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
        const billableMinutes = Math.max(1, Math.ceil(durationSeconds / 60));
        const pricePerMinute = Number(activeSession.pricePerMinute ?? 0);
        const amount =
          member.memberType === 'VIP' ? billableMinutes * pricePerMinute : 0;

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

  async getLoyaltySettings() {
    return this.getLoyaltySettingsItem();
  }

  async getHorseRaceSettings(): Promise<HorseRaceSettings> {
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: HORSE_RACE_CONFIG_KEY },
    });

    if (!setting?.value) {
      return { ...DEFAULT_HORSE_RACE_SETTINGS };
    }

    try {
      const parsed = JSON.parse(setting.value);
      return {
        top1Multiplier: Number(parsed?.top1Multiplier) || DEFAULT_HORSE_RACE_SETTINGS.top1Multiplier,
        top2Multiplier: Number(parsed?.top2Multiplier) || DEFAULT_HORSE_RACE_SETTINGS.top2Multiplier,
        top3Multiplier: Number(parsed?.top3Multiplier) || DEFAULT_HORSE_RACE_SETTINGS.top3Multiplier,
      };
    } catch {
      return { ...DEFAULT_HORSE_RACE_SETTINGS };
    }
  }

  async updateHorseRaceSettings(payload: UpdateHorseRaceSettingsDto): Promise<HorseRaceSettings> {
    const dataToSave = {
      top1Multiplier: payload.top1Multiplier,
      top2Multiplier: payload.top2Multiplier,
      top3Multiplier: payload.top3Multiplier,
    };

    const setting = await this.prisma.appSetting.findUnique({
      where: { key: HORSE_RACE_CONFIG_KEY },
    });

    if (setting) {
      await this.prisma.appSetting.update({
        where: { key: HORSE_RACE_CONFIG_KEY },
        data: { value: JSON.stringify(dataToSave) },
      });
    } else {
      await this.prisma.appSetting.create({
        data: {
          key: HORSE_RACE_CONFIG_KEY,
          value: JSON.stringify(dataToSave),
        },
      });
    }

    return this.getHorseRaceSettings();
  }

  async getLuckyEnvelopeSettings(memberId?: string) {
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: LUCKY_ENVELOPE_CONFIG_KEY },
    });

    let config = { ...DEFAULT_LUCKY_ENVELOPE_SETTINGS };
    let updatedAt = new Date().toISOString();

    if (setting?.value) {
      try {
        const parsed = JSON.parse(setting.value);
        config = {
          enabled: Boolean(parsed.enabled),
          startDate: parsed.startDate || undefined,
          endDate: parsed.endDate || undefined,
          pointCost: Math.max(1, Number(parsed.pointCost) || 10),
          minMinutes: Math.max(1, Number(parsed.minMinutes) || 60),
          maxMinutes: Math.max(
            Math.max(1, Number(parsed.minMinutes) || 60),
            Number(parsed.maxMinutes) || 360,
          ),
          maxClaims: Math.max(0, Number(parsed.maxClaims) || 0),
        };
        updatedAt = setting.updatedAt.toISOString();
      } catch {
        config = { ...DEFAULT_LUCKY_ENVELOPE_SETTINGS };
      }
    }

    const now = new Date();
    let isWithinTime = true;
    let reason: string | null = null;

    if (config.startDate) {
      const start = new Date(config.startDate);
      if (now < start) {
        isWithinTime = false;
        reason = 'Sự kiện Lì Xì Tết chưa bắt đầu';
      }
    }
    if (isWithinTime && config.endDate) {
      const end = new Date(config.endDate);
      if (now > end) {
        isWithinTime = false;
        reason = 'Sự kiện Lì Xì Tết đã kết thúc';
      }
    }

    const isActive = config.enabled && isWithinTime;
    if (!config.enabled && !reason) {
      reason = 'Sự kiện Lì Xì Tết đang tạm đóng';
    }

    let claimedCount = 0;
    let canClaim = isActive;

    if (memberId) {
      claimedCount = await this.prisma.memberTransaction.count({
        where: {
          memberId,
          note: {
            startsWith: LUCKY_ENVELOPE_NOTE_PREFIX,
          },
        },
      });

      if (config.maxClaims > 0 && claimedCount >= config.maxClaims) {
        canClaim = false;
        if (!reason) {
          reason = `Bạn đã nhận đủ ${config.maxClaims} lần lì xì`;
        }
      }
    }

    return {
      ...config,
      isActive,
      claimedCount,
      canClaim,
      reason,
      updatedAt,
    };
  }

  async updateLuckyEnvelopeSettings(payload: UpdateLuckyEnvelopeSettingsDto) {
    if (payload.minMinutes > payload.maxMinutes) {
      throw new BadRequestException('Phút tối thiểu không được lớn hơn phút tối đa');
    }
    if (payload.startDate && payload.endDate) {
      if (new Date(payload.startDate) > new Date(payload.endDate)) {
        throw new BadRequestException('Ngày bắt đầu không được lớn hơn ngày kết thúc');
      }
    }

    const dataToSave = {
      enabled: Boolean(payload.enabled),
      startDate: payload.startDate || null,
      endDate: payload.endDate || null,
      pointCost: Math.max(1, Math.floor(payload.pointCost)),
      minMinutes: Math.max(1, Math.floor(payload.minMinutes)),
      maxMinutes: Math.max(Math.floor(payload.minMinutes), Math.floor(payload.maxMinutes)),
      maxClaims: Math.max(0, Math.floor(payload.maxClaims)),
    };

    await this.prisma.appSetting.upsert({
      where: { key: LUCKY_ENVELOPE_CONFIG_KEY },
      create: {
        key: LUCKY_ENVELOPE_CONFIG_KEY,
        value: JSON.stringify(dataToSave),
      },
      update: {
        value: JSON.stringify(dataToSave),
      },
    });

    return this.getLuckyEnvelopeSettings();
  }

  async openLuckyEnvelope(memberId: string, payload: OpenLuckyEnvelopeDto) {
    const createdBy = payload.createdBy?.trim() || 'client.loyalty.lucky_envelope';

    const enabled = await this.getLoyaltyFeatureEnabled();
    if (!enabled) {
      throw new BadRequestException('Tính năng điểm tích lũy đang tắt');
    }

    const settings = await this.getLuckyEnvelopeSettings(memberId);
    if (!settings.isActive) {
      throw new BadRequestException(settings.reason || 'Sự kiện Lì Xì Tết hiện không khả dụng');
    }

    if (settings.maxClaims > 0 && settings.claimedCount >= settings.maxClaims) {
      throw new BadRequestException(`Bạn đã nhận đủ ${settings.maxClaims} lượt lì xì`);
    }

    const pointCost = settings.pointCost;

    return this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Không tìm thấy hội viên');
      }

      const before = await this.buildLoyaltySnapshot(memberId, tx);
      if (before.availablePoints < pointCost) {
        throw new BadRequestException(
          `Không đủ điểm tích lũy. Cần ${pointCost} điểm, hiện bạn có ${before.availablePoints} điểm`,
        );
      }

      // Check claim count again inside transaction for concurrency safety
      if (settings.maxClaims > 0) {
        const currentClaimed = await tx.memberTransaction.count({
          where: {
            memberId,
            note: {
              startsWith: LUCKY_ENVELOPE_NOTE_PREFIX,
            },
          },
        });
        if (currentClaimed >= settings.maxClaims) {
          throw new BadRequestException(`Bạn đã nhận đủ ${settings.maxClaims} lượt lì xì`);
        }
      }

      const loyaltySettings = await this.getLoyaltySettingsItem(tx);
      const pointsToMinutes = loyaltySettings.pointsToMinutes || 1;
      const costSeconds = pointCost * pointsToMinutes * 60;

      // 1. Calculate random won minutes using weighted fortune curve
      const min = settings.minMinutes;
      const max = settings.maxMinutes;
      const range = max - min;
      let wonMinutes = min;

      if (range > 0) {
        const rand = Math.random();
        if (rand < 0.60) {
          // Tier 1: 60% chance -> [min, min + 0.3 * range]
          wonMinutes = min + Math.random() * (0.30 * range);
        } else if (rand < 0.90) {
          // Tier 2: 30% chance -> [min + 0.3 * range, min + 0.7 * range]
          wonMinutes = min + 0.30 * range + Math.random() * (0.40 * range);
        } else {
          // Tier 3: 10% chance (Jackpot) -> [min + 0.7 * range, max]
          wonMinutes = min + 0.70 * range + Math.random() * (0.30 * range);
        }
      }
      const roundedMinutes = Math.min(max, Math.max(min, Math.round(wonMinutes / 5) * 5));
      const wonSeconds = roundedMinutes * 60;

      // 2. Pick a random blessing message
      const blessing = TET_BLESSING_MESSAGES[Math.floor(Math.random() * TET_BLESSING_MESSAGES.length)];

      // 3. Deduct loyalty points via transaction note starting with LOYALTY_REDEEM
      await tx.memberTransaction.create({
        data: {
          memberId,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: costSeconds,
          note: `${LUCKY_ENVELOPE_NOTE_PREFIX}: -${pointCost} diem doi li xi`,
          createdBy,
        },
      });

      // 4. Grant won promo minutes directly to member.playSeconds
      const updatedMember = await tx.member.update({
        where: { id: memberId },
        data: {
          playSeconds: {
            increment: wonSeconds,
          },
        },
      });

      await tx.memberTransaction.create({
        data: {
          memberId,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: wonSeconds,
          note: `TET_LUCKY_ENVELOPE_REWARD: +${roundedMinutes} phut - ${blessing}`,
          createdBy,
        },
      });

      // 5. Emit event log
      await tx.eventLog.create({
        data: {
          source: createdBy.startsWith('client.') ? EventSource.CLIENT : EventSource.ADMIN,
          eventType: 'member.loyalty.lucky_envelope',
          payload: {
            memberId,
            username: member.username,
            spentPoints: pointCost,
            wonMinutes: roundedMinutes,
            wonSeconds,
            blessing,
            at: new Date().toISOString(),
          },
        },
      });

      const loyalty = await this.buildLoyaltySnapshot(memberId, tx);
      const rankConfigs = await tx.loyaltyRankConfig.findMany({ orderBy: { minTopup: 'desc' } });

      return {
        wonMinutes: roundedMinutes,
        wonSeconds,
        spentPoints: pointCost,
        blessingMessage: blessing,
        loyalty,
        member: this.toMemberItem(
          updatedMember,
          this.calculateRankName(Number(updatedMember.totalTopup), rankConfigs),
          loyalty.availablePoints,
        ),
      };
    });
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

  async updateLoyaltySettings(payload: UpdateLoyaltySettingsDto) {
    const sanitizedMinutesPerPoint = payload.minutesPerPoint !== undefined
      ? Math.max(1, Math.floor(payload.minutesPerPoint))
      : undefined;
    const sanitizedPointsToMinutes = payload.pointsToMinutes !== undefined
      ? Math.max(1, Math.floor(payload.pointsToMinutes))
      : undefined;

    await this.prisma.$transaction(async (tx) => {
      await tx.pricingConfig.upsert({
        where: { name: LOYALTY_CONFIG_KEY },
        update: {
          isActive: payload.enabled,
        },
        create: {
          name: LOYALTY_CONFIG_KEY,
          pricePerMinute: 0,
          isActive: payload.enabled,
        },
      });

      if (sanitizedMinutesPerPoint !== undefined) {
        await tx.appSetting.upsert({
          where: { key: LOYALTY_MINUTES_PER_POINT_SETTING_KEY },
          update: { value: sanitizedMinutesPerPoint.toString() },
          create: { key: LOYALTY_MINUTES_PER_POINT_SETTING_KEY, value: sanitizedMinutesPerPoint.toString() },
        });

        await this.syncLoyaltyRankMinutesPerPoint(tx, sanitizedMinutesPerPoint);
      }

      if (payload.lowestRankMinutesPerPoint !== undefined) {
        const sanitizedLowest = Math.max(
          1,
          Math.floor(payload.lowestRankMinutesPerPoint),
        );
        await tx.appSetting.upsert({
          where: { key: LOYALTY_LOWEST_RANK_MINUTES_PER_POINT_SETTING_KEY },
          update: { value: sanitizedLowest.toString() },
          create: { key: LOYALTY_LOWEST_RANK_MINUTES_PER_POINT_SETTING_KEY, value: sanitizedLowest.toString() },
        });
      }

      if (sanitizedPointsToMinutes !== undefined) {
        await tx.appSetting.upsert({
          where: { key: LOYALTY_POINTS_TO_MINUTES_SETTING_KEY },
          update: { value: sanitizedPointsToMinutes.toString() },
          create: { key: LOYALTY_POINTS_TO_MINUTES_SETTING_KEY, value: sanitizedPointsToMinutes.toString() },
        });
      }

      if (payload.weekdayMultiplier !== undefined) {
        await tx.appSetting.upsert({
          where: { key: LOYALTY_WEEKDAY_MULTIPLIER_SETTING_KEY },
          update: { value: payload.weekdayMultiplier.toString() },
          create: { key: LOYALTY_WEEKDAY_MULTIPLIER_SETTING_KEY, value: payload.weekdayMultiplier.toString() },
        });
      }

      if (payload.weekendMultiplier !== undefined) {
        await tx.appSetting.upsert({
          where: { key: LOYALTY_WEEKEND_MULTIPLIER_SETTING_KEY },
          update: { value: payload.weekendMultiplier.toString() },
          create: { key: LOYALTY_WEEKEND_MULTIPLIER_SETTING_KEY, value: payload.weekendMultiplier.toString() },
        });
      }

      if (payload.horseRaceMinTopup !== undefined) {
        const topupVal = Math.max(0, payload.horseRaceMinTopup);
        await tx.appSetting.upsert({
          where: { key: LOYALTY_HORSE_RACE_MIN_TOPUP_KEY },
          update: { value: topupVal.toString() },
          create: { key: LOYALTY_HORSE_RACE_MIN_TOPUP_KEY, value: topupVal.toString() },
        });
      }

      if (payload.referralRewardPoints !== undefined) {
        await tx.appSetting.upsert({
          where: { key: LOYALTY_REFERRAL_REWARD_POINTS_KEY },
          update: { value: payload.referralRewardPoints.toString() },
          create: { key: LOYALTY_REFERRAL_REWARD_POINTS_KEY, value: payload.referralRewardPoints.toString() },
        });
      }
    });

    const settings = await this.getLoyaltySettingsItem();

    return {
      ...settings,
      updatedBy: payload.updatedBy?.trim() || 'admin.desktop',
    };
  }

  async getMemberLoyalty(memberId: string) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) {
      throw new NotFoundException('Không tìm thấy hội viên');
    }

    const settings = await this.getLoyaltySettingsItem();
    const [snapshot, dailyCheckin] = await Promise.all([
      this.buildLoyaltySnapshot(member.id, this.prisma),
      this.getDailyCheckinStatus(member.id, this.prisma),
    ]);

    const totalTopup = Number(member.totalTopup || 0);
    const canPlayHorseRace = settings.horseRaceMinTopup <= 0 || totalTopup >= settings.horseRaceMinTopup;

    return {
      enabled: settings.enabled,
      config: settings,
      member: this.toMemberItem(member),
      loyalty: snapshot,
      dailyCheckin,
      exchangeRate: {
        pointsToMinutes: settings.pointsToMinutes,
      },
      canPlayHorseRace,
    };
  }

  async recordMemberUsage(memberId: string, payload: RecordMemberUsageDto) {
    const note = payload.note?.trim() || 'SESSION_USAGE';
    const requestedSeconds = payload.usedSeconds;

    return this.prisma.$transaction(async (tx) => {
      const member = await tx.member.update({
        where: { id: memberId },
        data: { totalUsageSeconds: { increment: requestedSeconds } }
      }).catch(() => null);
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const canUsePromoTime = false; // Disabled for PREPAID and VIP, they must manually redeem
      let consumedSeconds = 0;
      let updatedMember = member;
      const enabled = await this.getLoyaltyFeatureEnabled(tx);
      const createdBy = enabled
        ? LOYALTY_USAGE_CREATED_BY
        : payload.createdBy?.trim() || 'client.session';

      // VIP Member logic: postpaid settled on session close — never deduct prepaid balance here
      if (member.memberType === 'VIP') {
        const loyalty = await this.buildLoyaltySnapshot(member.id, tx);
        return {
          member: this.toMemberItem(updatedMember),
          consumedSeconds: 0,
          requestedSeconds,
          enabled,
          loyalty,
          trackedAt: new Date().toISOString(),
        };
      }

      // COMBO Member logic: free play until comboExpiresAt OR limit reached, then fallback to cash balance
      if (member.memberType === 'COMBO' && member.comboExpiresAt) {
        if (new Date() <= member.comboExpiresAt) {
          if (member.isLimitedCombo) {
            const currentPlaySeconds = Math.max(0, member.playSeconds);
            if (currentPlaySeconds > 0) {
              const comboConsumed = Math.max(0, Math.min(currentPlaySeconds, requestedSeconds));
              consumedSeconds = comboConsumed;
              updatedMember = await tx.member.update({
                where: { id: member.id },
                data: { playSeconds: { decrement: comboConsumed } },
              });

              await tx.memberTransaction.create({
                data: {
                  memberId: member.id,
                  type: MemberTransactionType.ADJUSTMENT,
                  amountDelta: 0,
                  playSecondsDelta: -comboConsumed,
                  note: payload.note?.includes('PERIODIC')
                    ? 'PERIODIC: Session Usage'
                    : payload.note || `Trừ ${comboConsumed}s chơi Combo giới hạn`,
                  createdBy,
                },
              });

              if (comboConsumed >= requestedSeconds || Number(updatedMember.balance) <= 0) {
                const loyalty = await this.buildLoyaltySnapshot(member.id, tx);
                return {
                  member: this.toMemberItem(updatedMember),
                  consumedSeconds: comboConsumed,
                  requestedSeconds,
                  enabled,
                  loyalty,
                  trackedAt: new Date().toISOString(),
                };
              }
              // Otherwise fall through to deduct remainingSeconds (requestedSeconds - comboConsumed) from cash balance!
            } else if (Number(member.balance) <= 0) {
              throw new BadRequestException('Hội viên Combo đã hết thời lượng giới hạn');
            }
            // If currentPlaySeconds === 0 && balance > 0, fall through to deduct cash balance!
          } else {
            // Unlimited combo: free play within window
            const loyalty = await this.buildLoyaltySnapshot(member.id, tx);
            return {
              member: this.toMemberItem(updatedMember),
              consumedSeconds: requestedSeconds,
              requestedSeconds,
              enabled,
              loyalty,
              trackedAt: new Date().toISOString(),
            };
          }
        }
      }

      const mergeOrCreateTx = async (
        amountDelta: number,
        playSecondsDelta: number,
        txNote: string
      ) => {
        if (!txNote.includes('PERIODIC')) {
          await tx.memberTransaction.create({
            data: {
              memberId: member.id,
              type: MemberTransactionType.ADJUSTMENT,
              amountDelta,
              playSecondsDelta,
              note: txNote,
              createdBy,
            },
          });
          return;
        }

        const lastTx = await tx.memberTransaction.findFirst({
          where: { memberId: member.id },
          orderBy: { createdAt: 'desc' },
        });

        if (
          lastTx &&
          lastTx.note === txNote &&
          lastTx.createdBy === createdBy &&
          lastTx.type === MemberTransactionType.ADJUSTMENT
        ) {
          await tx.memberTransaction.update({
            where: { id: lastTx.id },
            data: {
              amountDelta: { increment: amountDelta },
              playSecondsDelta: { increment: playSecondsDelta },
            },
          });
        } else {
          await tx.memberTransaction.create({
            data: {
              memberId: member.id,
              type: MemberTransactionType.ADJUSTMENT,
              amountDelta,
              playSecondsDelta,
              note: txNote,
              createdBy,
            },
          });
        }
      };

      if (consumedSeconds > 0) {
        updatedMember = await tx.member.update({
          where: { id: member.id },
          data: {
            playSeconds: {
              decrement: consumedSeconds,
            },
          },
        });

        await mergeOrCreateTx(0, -consumedSeconds, note);
      }

      const remainingSeconds = requestedSeconds - consumedSeconds;
      if (remainingSeconds > 0) {
        const pc = await tx.pc.findFirst({
          where: { agentId: payload.createdBy?.trim() || 'client.session' },
        });

        let pricePerMinute = 200;
        if (pc) {
          const activeSession = await tx.session.findFirst({
            where: { pcId: pc.id, status: 'ACTIVE' },
          });
          if (activeSession && activeSession.pricePerMinute) {
            pricePerMinute = Number(activeSession.pricePerMinute);
          } else {
            const defaultGroup = await tx.pcGroup.findFirst({
              where: { isDefault: true },
            });
            const group = pc.groupId
              ? await tx.pcGroup.findUnique({ where: { id: pc.groupId } })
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
          }
        }

        const pricePerSecond = pricePerMinute / 60;
        const currentBalance = Number(member.balance);

        let costAmount = 0;
        if (pricePerSecond > 0) {
          const maxSecondsForBalance = currentBalance / pricePerSecond;
          costAmount = Number((remainingSeconds * pricePerSecond).toFixed(2));

          if (remainingSeconds >= Math.floor(maxSecondsForBalance) || (currentBalance - costAmount) < pricePerSecond) {
            costAmount = currentBalance;
          } else {
            costAmount = Math.min(costAmount, currentBalance);
          }
        }

        if (costAmount > 0) {
          updatedMember = await tx.member.update({
            where: { id: member.id },
            data: {
              balance: {
                decrement: costAmount,
              },
            },
          });

          await mergeOrCreateTx(-costAmount, -remainingSeconds, `${note}:CASH_CHARGE`);
        }
      }

      const loyalty = await this.buildLoyaltySnapshot(member.id, tx);

      return {
        member: this.toMemberItem(updatedMember),
        consumedSeconds,
        requestedSeconds,
        enabled,
        loyalty,
        trackedAt: new Date().toISOString(),
      };
    });
  }

  async redeemLoyaltyPoints(memberId: string, payload: RedeemLoyaltyPointsDto) {
    const requestedPoints = Math.max(1, Math.floor(payload.points));
    const createdBy = payload.createdBy?.trim() || LOYALTY_REDEEM_CREATED_BY;
    let note = payload.note?.trim();
    if (note) {
      if (!note.startsWith(LOYALTY_REDEEM_NOTE_PREFIX)) {
        note = `${LOYALTY_REDEEM_NOTE_PREFIX}: ${note}`;
      }
    } else {
      note = `${LOYALTY_REDEEM_NOTE_PREFIX}: doi ${requestedPoints} diem`;
    }

    return this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const enabled = await this.getLoyaltyFeatureEnabled(tx);
      if (!enabled) {
        throw new BadRequestException('Tinh nang diem tich luy dang tat');
      }

      const before = await this.buildLoyaltySnapshot(member.id, tx);
      if (before.availablePoints < requestedPoints) {
        throw new BadRequestException(
          `Khong du diem. Hien chi con ${before.availablePoints} diem`,
        );
      }

      const loyaltySettings = await this.getLoyaltySettingsItem(tx);
      const playSecondsDelta = requestedPoints * loyaltySettings.pointsToMinutes * 60;
      let updatedMember = member;

      updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          playSeconds: {
            increment: playSecondsDelta,
          },
        },
      });

      await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: playSecondsDelta,
          note,
          createdBy,
        },
      });

      const after = await this.buildLoyaltySnapshot(member.id, tx);

      return {
        member: this.toMemberItem(updatedMember),
        redeemedPoints: requestedPoints,
        grantedSeconds: playSecondsDelta,
        grantedMinutes: requestedPoints * loyaltySettings.pointsToMinutes,
        loyalty: after,
        redeemedAt: new Date().toISOString(),
      };
    });
  }

  async claimDailyLoyaltyCheckin(memberId: string, payload: LoyaltyDailyCheckinDto) {
    const createdBy = payload.createdBy?.trim() || LOYALTY_DAILY_CHECKIN_CREATED_BY;

    return this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const enabled = await this.getLoyaltyFeatureEnabled(tx);
      if (!enabled) {
        throw new BadRequestException('Tinh nang diem tich luy dang tat');
      }

      const todayDateKey = this.getDateKeyInTimeZone();
      const todayDateValue = this.dateKeyToUtcDate(todayDateKey);
      const note =
        payload.note?.trim() || `${LOYALTY_DAILY_CHECKIN_NOTE_PREFIX}:${todayDateKey}`;

      try {
        await tx.memberDailyCheckin.create({
          data: {
            memberId: member.id,
            checkinDate: todayDateValue,
            createdBy,
            note,
          },
        });
      } catch (error) {
        if (
          error instanceof Prisma.PrismaClientKnownRequestError &&
          error.code === 'P2002'
        ) {
          throw new ConflictException(
            'Hom nay ban da diem danh roi. Vui long quay lai vao ngay mai.',
          );
        }

        throw error;
      }

      const streakAfterCheckin = await this.getCurrentDailyCheckinStreak(member.id, tx);
      const bonusPoints =
        streakAfterCheckin > 0 &&
          streakAfterCheckin % LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS === 0
          ? LOYALTY_DAILY_CHECKIN_BONUS_POINTS
          : 0;
      const totalGainedPoints = LOYALTY_DAILY_CHECKIN_POINTS + bonusPoints;
      const loyaltySettings = await this.getLoyaltySettingsItem(tx);
      const rewardSeconds = totalGainedPoints * loyaltySettings.minutesPerPoint * 60;
      const noteWithBonus =
        bonusPoints > 0
          ? `${note}:STREAK_BONUS_${streakAfterCheckin}D_PLUS_${bonusPoints}`
          : note;
      // Điểm danh chỉ thưởng Điểm Tích Lũy (Loyalty Points), không thưởng trực tiếp vào tiền/giờ
      await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: rewardSeconds, // Tương đương số điểm thưởng (bonusPoints calculation sẽ gom dòng này)
          note: noteWithBonus,
          createdBy: LOYALTY_USAGE_CREATED_BY,
        },
      });

      const [loyalty, dailyCheckin] = await Promise.all([
        this.buildLoyaltySnapshot(member.id, tx),
        this.getDailyCheckinStatus(member.id, tx),
      ]);

      return {
        member: this.toMemberItem(member),
        loyalty,
        dailyCheckin,
        gainedPoints: totalGainedPoints,
        bonusPoints,
        streakDays: streakAfterCheckin,
        checkedInAt: new Date().toISOString(),
      };
    });
  }

  async spinLoyaltyPoints(memberId: string, payload: { createdBy?: string; note?: string }) {
    const betPoints = 5;
    const createdBy = payload.createdBy?.trim() || 'client.loyalty.spin';

    const enabled = await this.getLoyaltyFeatureEnabled();
    if (!enabled) {
      throw new BadRequestException('Tính năng điểm tích lũy đang tắt');
    }

    const now = Date.now();
    const lastSpinAt = MembersService.spinLockByMemberId.get(memberId) ?? 0;
    if (now - lastSpinAt < 2500) {
      throw new BadRequestException('Vòng quay đang quay, vui lòng chờ trong giây lát!');
    }
    MembersService.spinLockByMemberId.set(memberId, now);

    const result = await this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Không tìm thấy hội viên');
      }

      const before = await this.buildLoyaltySnapshot(memberId, tx);
      if (before.availablePoints < betPoints) {
        throw new BadRequestException(`Không đủ điểm. Hiện chỉ có ${before.availablePoints} điểm`);
      }

      const loyaltySettings = await this.getLoyaltySettingsItem(tx);
      const spendSecondsPerPoint = loyaltySettings.pointsToMinutes * 60;

      // 1. Deduct bet points (5 points)
      const secondsToSpend = betPoints * spendSecondsPerPoint;
      const spendNote = payload.note?.trim() || `LUCKY_SPIN: spend ${betPoints} points`;

      // Do not decrement playSeconds from member table (spending loyalty points, not promo hours)
      await tx.memberTransaction.create({
        data: {
          memberId,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: -secondsToSpend,
          note: spendNote,
          createdBy,
        },
      });

      // Pseudo-redemption transaction to deduct Loyalty Points
      await tx.memberTransaction.create({
        data: {
          memberId,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: secondsToSpend,
          note: `${LOYALTY_REDEEM_NOTE_PREFIX}: ${spendNote}`,
          createdBy: LOYALTY_REDEEM_CREATED_BY,
        },
      });

      // 2. Roll the dice for Spin
      const prizeTable = await this.getSpinPrizeTable(tx);
      let wonMinutes = 0;

      const rand = Math.random() * 100;
      let cumulativeChance = 0;
      for (const prize of prizeTable) {
        cumulativeChance += prize.chance;
        if (rand <= cumulativeChance) {
          wonMinutes = prize.minutes;
          break;
        }
      }

      if (wonMinutes === 0 && prizeTable.length > 0 && rand > cumulativeChance) {
        wonMinutes = prizeTable[0].minutes; // Fallback
      }

      // 3. Reward won minutes (Promo Playtime)
      if (wonMinutes > 0) {
        const secondsToReward = wonMinutes * 60;
        const rewardNote = `LUCKY_SPIN_WIN: won ${wonMinutes} minutes`;

        if (member.memberType === 'VIP') {
          await this.applyVipTimeDiscount(tx, memberId, secondsToReward, rewardNote, createdBy);
        } else {
          await tx.member.update({
            where: { id: memberId },
            data: { playSeconds: { increment: secondsToReward } },
          });
          await tx.memberTransaction.create({
            data: {
              memberId,
              type: MemberTransactionType.ADJUSTMENT,
              amountDelta: 0,
              playSecondsDelta: secondsToReward,
              note: rewardNote,
              createdBy,
            },
          });
        }
      }

      await tx.eventLog.create({
        data: {
          source: EventSource.CLIENT,
          eventType: 'member.loyalty.spin',
          pcId: null,
          payload: {
            memberId,
            betPoints,
            wonMinutes,
            at: new Date().toISOString(),
          },
        },
      });

      const loyalty = await this.buildLoyaltySnapshot(memberId, tx);
      const updatedMember = await tx.member.findUnique({ where: { id: memberId } });
      const rankConfigs = await tx.loyaltyRankConfig.findMany({ orderBy: { minTopup: 'desc' } });

      return {
        wonMinutes,
        loyalty,
        member: this.toMemberItem(
          updatedMember!,
          this.calculateRankName(Number(updatedMember!.totalTopup), rankConfigs),
          loyalty.availablePoints,
        ),
      };
    });

    await this.emitMemberAccountChanged(result.member, 'LUCKY_SPIN', createdBy);
    return result;
  }

  async runHorseRace(memberId: string, payload: HorseRaceDto) {
    const betPoints = Math.max(1, Math.floor(payload.betPoints));
    if (betPoints > 100) {
      throw new BadRequestException('Chỉ được cược tối đa 100 điểm mỗi lượt');
    }
    const selectedHorse = payload.selectedHorse;
    const createdBy = payload.createdBy?.trim() || 'client.horse_race';

    const enabled = await this.getLoyaltyFeatureEnabled();
    if (!enabled) {
      throw new BadRequestException('Tính năng điểm tích lũy đang tắt');
    }

    const result = await this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Không tìm thấy hội viên');
      }

      const before = await this.buildLoyaltySnapshot(memberId, tx);
      if (before.availablePoints < betPoints) {
        throw new BadRequestException(`Không đủ điểm cược. Hiện chỉ có ${before.availablePoints} điểm`);
      }

      const loyaltySettings = await this.getLoyaltySettingsItem(tx);
      if (Number(member.totalTopup) < loyaltySettings.horseRaceMinTopup) {
        throw new BadRequestException(`Tính năng này chỉ dành cho hạng ${loyaltySettings.horseRaceMinRankName} trở lên.`);
      }

      const spendSecondsPerPoint = loyaltySettings.pointsToMinutes * 60;
      const earnSecondsPerPoint = loyaltySettings.minutesPerPoint * 60;

      // 1. Deduct bet points
      const secondsToSpend = betPoints * spendSecondsPerPoint;
      const spendNote = `HORSE_RACE_BET: bet ${betPoints} points on horse #${selectedHorse + 1}`;

      // Do not decrement playSeconds from member table (spending loyalty points, not promo hours)
      await tx.memberTransaction.create({
        data: {
          memberId,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: -secondsToSpend,
          note: spendNote,
          createdBy,
        },
      });

      // Pseudo-redemption transaction to deduct Loyalty Points
      await tx.memberTransaction.create({
        data: {
          memberId,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: secondsToSpend,
          note: `${LOYALTY_REDEEM_NOTE_PREFIX}: ${spendNote}`,
          createdBy: LOYALTY_REDEEM_CREATED_BY,
        },
      });

      // 2. Roll the dice
      const horses = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
      for (let i = horses.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [horses[i], horses[j]] = [horses[j], horses[i]];
      }
      const finishOrder = horses;

      const rank = finishOrder.indexOf(selectedHorse); // 0 for 1st, 1 for 2nd, 2 for 3rd
      const isWin = rank < 3;

      let wonPoints = 0;
      if (rank === 0) wonPoints = Math.floor(betPoints * 3);
      else if (rank === 1) wonPoints = Math.floor(betPoints * 2.25);
      else if (rank === 2) wonPoints = Math.floor(betPoints * 1.5);

      // 3. Reward if won (Loyalty Points)
      if (isWin && wonPoints > 0) {
        const rankConfigs = await tx.loyaltyRankConfig.findMany({ orderBy: { minTopup: 'desc' } });
        const memberRank = rankConfigs.find(
          (r) => Number(member.totalTopup) >= Number(r.minTopup)
        );
        const minutesPerPoint = memberRank?.minutesPerPoint || loyaltySettings.minutesPerPoint || 15;
        const secondsToReward = wonPoints * minutesPerPoint * 60;
        const rewardNote = `HORSE_RACE_REWARD: won ${wonPoints} points (Rank ${rank + 1})`;

        await tx.memberTransaction.create({
          data: {
            memberId: member.id,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta: 0,
            playSecondsDelta: secondsToReward,
            note: rewardNote,
            createdBy: LOYALTY_USAGE_CREATED_BY,
          },
        });
      }

      await tx.eventLog.create({
        data: {
          source: EventSource.CLIENT,
          eventType: 'member.loyalty.horse_race',
          pcId: null,
          payload: {
            memberId,
            betPoints,
            selectedHorse,
            finishOrder,
            rank,
            isWin,
            wonPoints,
            at: new Date().toISOString(),
          },
        },
      });

      const loyalty = await this.buildLoyaltySnapshot(memberId, tx);

      return {
        finishOrder,
        rank,
        isWin,
        wonPoints,
        loyalty,
        playedAt: new Date().toISOString(),
      };
    });

    const updatedMember = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (updatedMember) {
      const rankConfigs = await this.prisma.loyaltyRankConfig.findMany({ orderBy: { minTopup: 'desc' } });
      const memberItem = this.toMemberItem(
        updatedMember,
        this.calculateRankName(Number(updatedMember.totalTopup), rankConfigs),
        result.loyalty.availablePoints,
      );
      await this.emitMemberAccountChanged(memberItem, 'HORSE_RACE', createdBy);
    }

    return result;
  }

  async applyPetLoyaltyPoints(memberId: string, payload: PetLoyaltyPointsDto) {
    const action = payload.action;
    const points = Math.trunc(payload.points);
    const requestedBy = payload.createdBy?.trim() || 'client.virtual_pet';

    if (action === 'REWARD' && points > 12) {
      throw new BadRequestException('Moi lan thu ao chi thuong toi da 12 diem');
    }

    const enabled = await this.getLoyaltyFeatureEnabled();
    if (!enabled) {
      throw new BadRequestException('Tinh nang diem tich luy dang tat');
    }

    return this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      const before = await this.buildLoyaltySnapshot(memberId, tx);
      if (action === 'SPEND' && before.availablePoints < points) {
        throw new BadRequestException(
          `Khong du diem. Hien chi con ${before.availablePoints} diem`,
        );
      }

      const loyaltySettings = await this.getLoyaltySettingsItem(tx);
      const spendSecondsPerPoint = loyaltySettings.pointsToMinutes * 60;
      const earnSecondsPerPoint = loyaltySettings.minutesPerPoint * 60;

      if (action === 'SPEND') {
        const secondsToSpend = points * spendSecondsPerPoint;
        const note = payload.note?.trim() || `${LOYALTY_PET_SPEND_NOTE_PREFIX}: spend ${points} points`;
        if (member.memberType === 'VIP') {
          await this.applyVipTimeDiscount(tx, memberId, -secondsToSpend, note, LOYALTY_REDEEM_CREATED_BY);
        } else {
          await tx.member.update({
            where: { id: memberId },
            data: { playSeconds: { decrement: secondsToSpend } },
          });
          await tx.memberTransaction.create({
            data: {
              memberId,
              type: MemberTransactionType.ADJUSTMENT,
              amountDelta: 0,
              playSecondsDelta: -secondsToSpend,
              note,
              createdBy: LOYALTY_REDEEM_CREATED_BY,
            },
          });
        }

        // Pseudo-redemption transaction to deduct Loyalty Points
        await tx.memberTransaction.create({
          data: {
            memberId,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta: 0,
            playSecondsDelta: secondsToSpend,
            note: `${LOYALTY_REDEEM_NOTE_PREFIX}: ${note}`,
            createdBy: LOYALTY_REDEEM_CREATED_BY,
          },
        });
      } else {
        const secondsToReward = points * earnSecondsPerPoint;
        const note = payload.note?.trim() || `${LOYALTY_PET_REWARD_NOTE_PREFIX}: reward ${points} points`;
        if (member.memberType === 'VIP') {
          await this.applyVipTimeDiscount(tx, memberId, secondsToReward, note, LOYALTY_USAGE_CREATED_BY);
        } else {
          await tx.member.update({
            where: { id: memberId },
            data: { playSeconds: { increment: secondsToReward } },
          });
          await tx.memberTransaction.create({
            data: {
              memberId,
              type: MemberTransactionType.ADJUSTMENT,
              amountDelta: 0,
              playSecondsDelta: secondsToReward,
              note,
              createdBy: LOYALTY_USAGE_CREATED_BY,
            },
          });
        }

        // Pseudo-usage transaction to add Loyalty Points
        await tx.memberTransaction.create({
          data: {
            memberId,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta: 0,
            playSecondsDelta: -secondsToReward,
            note,
            createdBy: LOYALTY_USAGE_CREATED_BY,
          },
        });
      }

      await tx.eventLog.create({
        data: {
          source: EventSource.CLIENT,
          eventType: 'member.loyalty.pet_points',
          pcId: null,
          payload: {
            memberId,
            action,
            points,
            requestedBy,
            at: new Date().toISOString(),
          },
        },
      });

      const [updatedMember, rankConfigs, loyalty] = await Promise.all([
        tx.member.findUnique({ where: { id: memberId } }),
        tx.loyaltyRankConfig.findMany({ orderBy: { minTopup: 'desc' } }),
        this.buildLoyaltySnapshot(memberId, tx),
      ]);

      return {
        member: this.toMemberItem(
          updatedMember!,
          this.calculateRankName(Number(updatedMember!.totalTopup), rankConfigs),
          loyalty.availablePoints,
        ),
        loyalty,
        action,
        points,
        updatedAt: new Date().toISOString(),
      };
    });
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

  async topupMember(memberId: string, payload: TopupMemberDto) {
    const amount = this.roundMoney(payload.amount);
    const createdBy = payload.createdBy?.trim() || 'admin.web';

    const [result, rankConfigs] = await this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Khong tim thay hoi vien');
      }

      let bonusSeconds = 0;
      let finalNote = payload.note ?? 'Nap tien';
      if (amount > 0) {
        const bonus = await this.calculateTopupBonus(amount, tx);
        if (bonus > 0) {
          let ratePerHour = payload.ratePerHour && payload.ratePerHour > 0 ? payload.ratePerHour : 0;
          if (ratePerHour <= 0) {
            const defaultGroup = await tx.pcGroup.findFirst({
              where: { isDefault: true },
            });
            const baseRate = Number(
              defaultGroup?.memberHourlyRate ||
              defaultGroup?.hourlyRate ||
              7000,
            );
            ratePerHour = await this.getEffectiveHourlyRate(baseRate);
            if (ratePerHour <= 0) ratePerHour = 7000;
          }

          bonusSeconds = Math.round((bonus / ratePerHour) * 3600);
          const bonusMinutes = Math.floor(bonusSeconds / 60);
          finalNote += ` (+${bonus.toLocaleString('en-US')} KM ~ ${bonusMinutes >= 60 ? (bonusSeconds / 3600).toFixed(1) + 'h' : bonusMinutes + 'p'})`;
        }
      }

      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          balance: {
            increment: amount,
          },
          totalTopup: {
            increment: amount, // Only count original amount toward rank, not bonus
          },
          ...(bonusSeconds > 0
            ? {
                playSeconds: {
                  increment: bonusSeconds,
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
          playSecondsDelta: bonusSeconds,
          note: finalNote,
          createdBy,
        },
      });

      await tx.eventLog.create({
        data: {
          source: EventSource.SERVER,
          eventType: 'member.topup',
          pcId: null,
          payload: {
            memberId: member.id,
            username: member.username,
            amount,
            bonusSeconds,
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
    await this.emitMemberAccountChanged(member, 'TOPUP', createdBy);
    this.realtime.emitToAll('finance.changed', {
      reason: 'TOPUP',
      memberId: member.id,
      amount,
    });

    return {
      member,
      transaction: this.toTransactionItem(result.transaction),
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

      // Resolve effective rate per hour to convert gift money into promo seconds
      let ratePerHour = payload.ratePerHour && payload.ratePerHour > 0 ? payload.ratePerHour : 0;
      if (ratePerHour <= 0) {
        const defaultGroup = await tx.pcGroup.findFirst({
          where: { isDefault: true },
        });
        const baseRate = Number(
          defaultGroup?.memberHourlyRate ||
          defaultGroup?.hourlyRate ||
          7000,
        );
        ratePerHour = await this.getEffectiveHourlyRate(baseRate);
        if (ratePerHour <= 0) ratePerHour = 7000;
      }

      const grantSeconds = Math.round((amount / ratePerHour) * 3600);
      const grantMinutes = Math.floor(grantSeconds / 60);
      const grantHours = grantMinutes / 60;
      const timeStr = grantHours >= 1
        ? `${Math.floor(grantHours)}h${grantMinutes % 60 ? (grantMinutes % 60) + 'p' : ''}`
        : `${grantMinutes}p`;
      const finalNote = payload.note
        ? `${payload.note} (+${timeStr} KM ~ ${amount.toLocaleString('en-US')}đ)`
        : `Tặng tiền miễn phí (+${timeStr} KM ~ ${amount.toLocaleString('en-US')}đ)`;

      // Increment playSeconds only. Balance and totalTopup remain untouched!
      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          playSeconds: {
            increment: grantSeconds,
          },
        },
      });

      const transaction = await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          playSecondsDelta: grantSeconds,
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
            grantSeconds,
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
      take: 200,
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

      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          balance: {
            increment: amountDelta,
          },
        },
      });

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
        throw new BadRequestException('So du khong du de chuyen tien');
      }

      const [updatedSource, updatedTarget] = await Promise.all([
        tx.member.update({
          where: { id: source.id },
          data: {
            balance: {
              decrement: amount,
            },
          },
        }),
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
        console.warn('[MembersService] Failed to send push notification:', err?.message || err);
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

    const items: Array<ReturnType<MembersService['toTopupRequestItem']>> = [];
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

      let bonusSeconds = 0;
      let finalNote = requestPayload.note || 'Hội viên yêu cầu nạp tiền (được duyệt)';
      if (requestPayload.amount > 0) {
        const bonus = await this.calculateTopupBonus(requestPayload.amount, tx);
        if (bonus > 0) {
          const defaultGroup = await tx.pcGroup.findFirst({
            where: { isDefault: true },
          });
          const baseRate = Number(
            defaultGroup?.memberHourlyRate ||
            defaultGroup?.hourlyRate ||
            7000,
          );
          let ratePerHour = await this.getEffectiveHourlyRate(baseRate);
          if (ratePerHour <= 0) ratePerHour = 7000;

          bonusSeconds = Math.round((bonus / ratePerHour) * 3600);
          const bonusMinutes = Math.floor(bonusSeconds / 60);
          finalNote += ` (+${bonus.toLocaleString('en-US')} KM ~ ${bonusMinutes >= 60 ? (bonusSeconds / 3600).toFixed(1) + 'h' : bonusMinutes + 'p'})`;
        }
      }

      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          balance: {
            increment: requestPayload.amount,
          },
          totalTopup: {
            increment: requestPayload.amount, // Only count original amount toward rank, not bonus
          },
          ...(bonusSeconds > 0
            ? {
                playSeconds: {
                  increment: bonusSeconds,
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
          playSecondsDelta: bonusSeconds,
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
      };
    });

    await this.emitMemberAccountChanged(result.member, 'TOPUP_APPROVED', approvedBy);
    this.realtime.emitToAll('member.topup.resolved', {
      ...result.request,
      status: 'APPROVED',
    });
    this.realtime.emitToAll('finance.changed', {
      reason: 'TOPUP_APPROVED',
      memberId: result.member.id,
      amount: result.request.amount,
    });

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

    const items: Array<ReturnType<MembersService['toWithdrawRequestItem']>> = [];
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

      const updatedMember = await tx.member.update({
        where: { id: member.id },
        data: {
          balance: {
            decrement: requestPayload.amount,
          },
        },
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

  async getLoyaltyRanks() {
    return this.prisma.loyaltyRankConfig.findMany({
      orderBy: { minTopup: 'desc' },
    });
  }

  async getLoyaltySpinSettings() {
    const setting = await this.prisma.appSetting.findUnique({
      where: { key: LOYALTY_SPIN_CONFIG_KEY },
    });

    let prizeTable: SpinPrizeItem[];
    if (!setting?.value) {
      prizeTable = DEFAULT_SPIN_PRIZE_TABLE.map((item) => ({ ...item }));
    } else {
      try {
        prizeTable = this.normalizeSpinPrizeTable(JSON.parse(setting.value));
      } catch {
        prizeTable = DEFAULT_SPIN_PRIZE_TABLE.map((item) => ({ ...item }));
      }
    }

    const totalChance = prizeTable.reduce((sum, item) => sum + item.chance, 0);

    return {
      items: prizeTable.map((item) => ({
        minutes: item.minutes,
        chance: item.chance,
        label: item.label,
      })),
      totalChance: Number(totalChance.toFixed(4)),
      updatedAt: (setting?.updatedAt ?? new Date()).toISOString(),
    };
  }

  async updateLoyaltySpinSettings(payload: UpdateSpinPrizeSettingsDto) {
    const normalized = this.normalizeSpinPrizeTable(payload.items);
    const totalChance = normalized.reduce((sum, item) => sum + item.chance, 0);

    if (Math.abs(totalChance - 100) > 0.0001) {
      throw new BadRequestException(
        `Tong ty le phai bang 100%. Hien tai: ${Number(totalChance.toFixed(4))}%`,
      );
    }

    const updatedBy = payload.updatedBy?.trim() || 'admin.desktop';
    const updated = await this.prisma.appSetting.upsert({
      where: { key: LOYALTY_SPIN_CONFIG_KEY },
      update: {
        value: JSON.stringify(normalized.map((item) => ({
          minutes: item.minutes,
          chance: item.chance,
        }))),
      },
      create: {
        key: LOYALTY_SPIN_CONFIG_KEY,
        value: JSON.stringify(normalized.map((item) => ({
          minutes: item.minutes,
          chance: item.chance,
        }))),
      },
    });

    return {
      items: normalized,
      totalChance: Number(totalChance.toFixed(4)),
      updatedAt: updated.updatedAt.toISOString(),
      updatedBy,
    };
  }

  async updateLoyaltyRank(rankId: string, payload: UpdateLoyaltyRankDto) {
    const updated = await this.prisma.loyaltyRankConfig.update({
      where: { id: rankId },
      data: {
        rankName: payload.rankName,
        minTopup: payload.minTopup,
        bonusPercent: payload.bonusPercent,
        minutesPerPoint: payload.minutesPerPoint,
      },
    });

    return updated;
  }

  async rebuildRanks(maxThreshold: number) {
    if (!Number.isFinite(maxThreshold) || maxThreshold <= 0) {
      throw new BadRequestException('Ngưỡng tối đa không hợp lệ');
    }

    const categories = [
      'Sắt', 'Đồng', 'Bạc', 'Vàng', 'Bạch Kim',
      'Tinh Anh', 'Kim Cương', 'Cao Thủ', 'Đại Cao Thủ', 'Thách Đấu'
    ];
    const tiersPerCategory = 10;
    const totalRanks = categories.length * tiersPerCategory;

    const loyaltySettings = await this.getLoyaltySettingsItem();
    const endMinutes = Math.max(1, Math.floor(loyaltySettings.minutesPerPoint));
    const startMinutes = loyaltySettings.lowestRankMinutesPerPoint > 0
      ? Math.max(1, Math.floor(loyaltySettings.lowestRankMinutesPerPoint))
      : endMinutes * 10;
    const startBonus = 0;
    const endBonus = 100;

    return this.prisma.$transaction(async (tx) => {
      await tx.loyaltyRankConfig.deleteMany({});

      for (let i = 0; i < totalRanks; i++) {
        const catIndex = Math.floor(i / tiersPerCategory);
        const tier = (i % tiersPerCategory) + 1;
        const rankName = `${categories[catIndex]} ${tier}`;
        const factor = i / (totalRanks - 1);
        const topupFactor = Math.pow(factor, 2);
        const minTopup = Math.round(maxThreshold * topupFactor);
        const rawMinutes = startMinutes - (startMinutes - endMinutes) * factor;
        const minutesPerPoint = Number(rawMinutes.toFixed(4));
        const bonusPercent = Math.round(startBonus + (endBonus - startBonus) * factor);

        await tx.loyaltyRankConfig.create({
          data: {
            rankName,
            minTopup,
            bonusPercent,
            minutesPerPoint
          }
        });
      }

      return {
        success: true,
        count: totalRanks,
        maxThreshold,
        startMinutes,
        endMinutes,
      };
    });
  }

  private async syncLoyaltyRankMinutesPerPoint(
    tx: Prisma.TransactionClient,
    baseMinutesPerPoint: number,
  ) {
    const ranks = await tx.loyaltyRankConfig.findMany({
      orderBy: [
        { minTopup: 'asc' },
        { createdAt: 'asc' },
      ],
    });

    if (ranks.length === 0) {
      return;
    }

    const loyaltySettings = await this.getLoyaltySettingsItem(tx);
    const endMinutes = Math.max(1, Math.floor(baseMinutesPerPoint));
    const startMinutes = loyaltySettings.lowestRankMinutesPerPoint > 0
      ? Math.max(1, Math.floor(loyaltySettings.lowestRankMinutesPerPoint))
      : endMinutes * 10;
    const denominator = Math.max(1, ranks.length - 1);

    for (let i = 0; i < ranks.length; i++) {
      const factor = i / denominator;
      const rawMinutes = startMinutes - (startMinutes - endMinutes) * factor;
      const minutesPerPoint = Number(rawMinutes.toFixed(4));

      await tx.loyaltyRankConfig.update({
        where: { id: ranks[i].id },
        data: { minutesPerPoint },
      });
    }
  }

  private async getLoyaltySettingsItem(
    tx?: Prisma.TransactionClient,
  ): Promise<{
    enabled: boolean;
    minutesPerPoint: number;
    lowestRankMinutesPerPoint: number;
    pointsToMinutes: number;
    weekdayMultiplier: number;
    weekendMultiplier: number;
    currentMultiplier: number;
    horseRaceMinTopup: number;
    horseRaceMinRankName: string;
    referralRewardPoints: number;
    updatedAt: string;
  }> {
    const prisma = tx ?? this.prisma;
    const [config, minutesSetting, lowestRankSetting, redeemSetting, weekdaySetting, weekendSetting, horseRaceSetting, referralSetting, rankConfigs] = await Promise.all([
      prisma.pricingConfig.findUnique({
        where: { name: LOYALTY_CONFIG_KEY },
      }),
      prisma.appSetting.findUnique({
        where: { key: LOYALTY_MINUTES_PER_POINT_SETTING_KEY },
      }),
      prisma.appSetting.findUnique({
        where: { key: LOYALTY_LOWEST_RANK_MINUTES_PER_POINT_SETTING_KEY },
      }),
      prisma.appSetting.findUnique({
        where: { key: LOYALTY_POINTS_TO_MINUTES_SETTING_KEY },
      }),
      prisma.appSetting.findUnique({
        where: { key: LOYALTY_WEEKDAY_MULTIPLIER_SETTING_KEY },
      }),
      prisma.appSetting.findUnique({
        where: { key: LOYALTY_WEEKEND_MULTIPLIER_SETTING_KEY },
      }),
      prisma.appSetting.findUnique({
        where: { key: LOYALTY_HORSE_RACE_MIN_TOPUP_KEY },
      }),
      prisma.appSetting.findUnique({
        where: { key: LOYALTY_REFERRAL_REWARD_POINTS_KEY },
      }),
      prisma.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'asc' },
      }),
    ]);

    const minutesPerPoint = this.parseLoyaltyRateSetting(
      minutesSetting?.value,
      LOYALTY_MINUTES_PER_POINT,
    );
    const lowestRankMinutesPerPoint = this.parseLoyaltyRateSetting(
      lowestRankSetting?.value,
      0, // Using 0 as fallback indicates it's not set
    );
    const pointsToMinutes = this.parseLoyaltyRateSetting(
      redeemSetting?.value,
      LOYALTY_POINTS_TO_MINUTES,
    );

    const parseMultiplier = (val: string | null | undefined, fallback: number) => {
      const num = Number(val);
      return Number.isFinite(num) && num > 0 ? num : fallback;
    };
    const weekdayMultiplier = parseMultiplier(weekdaySetting?.value, 1.0);
    const weekendMultiplier = parseMultiplier(weekendSetting?.value, 2.0);

    const horseRaceMinTopup = Number(horseRaceSetting?.value) || 0;
    let horseRaceMinRankName = "N/A";
    if (rankConfigs.length > 0) {
      const matched = [...rankConfigs].reverse().find(c => horseRaceMinTopup >= Number(c.minTopup));
      horseRaceMinRankName = matched?.rankName || rankConfigs[0].rankName;
    }
    const referralRewardPoints = referralSetting?.value ? Number(referralSetting.value) : 50;

    const day = new Date().getDay();
    const isWeekend = day === 0 || day === 6;
    const currentMultiplier = isWeekend ? weekendMultiplier : weekdayMultiplier;

    const updatedAtCandidates = [
      config?.updatedAt,
      minutesSetting?.updatedAt,
      lowestRankSetting?.updatedAt,
      redeemSetting?.updatedAt,
      weekdaySetting?.updatedAt,
      weekendSetting?.updatedAt,
      horseRaceSetting?.updatedAt,
    ].filter((item): item is Date => item instanceof Date);

    const updatedAt = updatedAtCandidates.length === 0
      ? new Date()
      : updatedAtCandidates.reduce((latest, current) =>
        current.getTime() > latest.getTime() ? current : latest,
        updatedAtCandidates[0]);

    return {
      enabled: config?.isActive ?? true,
      minutesPerPoint,
      lowestRankMinutesPerPoint,
      pointsToMinutes,
      weekdayMultiplier,
      weekendMultiplier,
      currentMultiplier,
      horseRaceMinTopup,
      horseRaceMinRankName,
      referralRewardPoints,
      updatedAt: updatedAt.toISOString(),
    };
  }

  private parseLoyaltyRateSetting(
    rawValue: string | null | undefined,
    fallback: number,
  ): number {
    const parsed = Number(rawValue);
    if (!Number.isFinite(parsed)) {
      return fallback;
    }

    const rounded = Math.floor(parsed);
    return rounded >= 1 ? rounded : fallback;
  }

  private async getLoyaltyFeatureEnabled(
    tx?: Prisma.TransactionClient,
  ): Promise<boolean> {
    const prisma = tx ?? this.prisma;
    const config = await prisma.pricingConfig.findUnique({
      where: { name: LOYALTY_CONFIG_KEY },
    });

    return config?.isActive ?? false;
  }

  private async getDailyCheckinStatus(
    memberId: string,
    tx: Prisma.TransactionClient | PrismaService,
  ) {
    const todayDateKey = this.getDateKeyInTimeZone();
    const todayDateValue = this.dateKeyToUtcDate(todayDateKey);

    const [todayCheckin, latestCheckin, dateRows] = await Promise.all([
      tx.memberDailyCheckin.findUnique({
        where: {
          memberId_checkinDate: {
            memberId,
            checkinDate: todayDateValue,
          },
        },
        select: {
          createdAt: true,
        },
      }),
      tx.memberDailyCheckin.findFirst({
        where: { memberId },
        orderBy: [{ checkinDate: 'desc' }, { createdAt: 'desc' }],
        select: {
          checkinDate: true,
          createdAt: true,
        },
      }),
      tx.memberDailyCheckin.findMany({
        where: { memberId },
        select: {
          checkinDate: true,
        },
        orderBy: [{ checkinDate: 'desc' }],
        take: 370,
      }),
    ]);
    const dateKeys = dateRows.map((x) => x.checkinDate.toISOString().slice(0, 10));
    const currentStreakDays = this.calculateCurrentDailyStreak(dateKeys, todayDateKey);
    const daysUntilNextBonus =
      currentStreakDays > 0
        ? (LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS -
          (currentStreakDays % LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS)) %
        LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS
        : LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS - 1;
    const bonusReadyToday =
      todayCheckin !== null &&
      currentStreakDays > 0 &&
      currentStreakDays % LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS === 0;

    return {
      timezone: LOYALTY_DAILY_CHECKIN_TIME_ZONE,
      pointsPerCheckin: LOYALTY_DAILY_CHECKIN_POINTS,
      bonusEveryDays: LOYALTY_DAILY_CHECKIN_BONUS_EVERY_DAYS,
      bonusPoints: LOYALTY_DAILY_CHECKIN_BONUS_POINTS,
      today: todayDateKey,
      checkedInToday: todayCheckin !== null,
      checkedInAt: todayCheckin?.createdAt.toISOString() ?? null,
      currentStreakDays,
      daysUntilNextBonus,
      bonusReadyToday,
      lastCheckinDate: latestCheckin
        ? latestCheckin.checkinDate.toISOString().slice(0, 10)
        : null,
      lastCheckinAt: latestCheckin?.createdAt.toISOString() ?? null,
    };
  }

  private async getCurrentDailyCheckinStreak(
    memberId: string,
    tx: Prisma.TransactionClient | PrismaService,
  ): Promise<number> {
    const rows = await tx.memberDailyCheckin.findMany({
      where: { memberId },
      select: {
        checkinDate: true,
      },
      orderBy: [{ checkinDate: 'desc' }],
      take: 370,
    });
    const todayDateKey = this.getDateKeyInTimeZone();
    const dateKeys = rows.map((x) => x.checkinDate.toISOString().slice(0, 10));
    return this.calculateCurrentDailyStreak(dateKeys, todayDateKey);
  }

  private calculateCurrentDailyStreak(
    dateKeysDesc: string[],
    todayDateKey: string,
  ): number {
    if (dateKeysDesc.length === 0) {
      return 0;
    }

    const dateKeySet = new Set(dateKeysDesc);
    const hasToday = dateKeySet.has(todayDateKey);
    const anchorDateKey = hasToday
      ? todayDateKey
      : this.shiftDateKey(todayDateKey, -1);

    let streak = 0;
    let cursor = anchorDateKey;
    while (dateKeySet.has(cursor)) {
      streak += 1;
      cursor = this.shiftDateKey(cursor, -1);
    }

    return streak;
  }

  private getDateKeyInTimeZone(date: Date = new Date()): string {
    const formatter = new Intl.DateTimeFormat('en-CA', {
      timeZone: LOYALTY_DAILY_CHECKIN_TIME_ZONE,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
    });

    return formatter.format(date);
  }

  private dateKeyToUtcDate(dateKey: string): Date {
    const [yearRaw, monthRaw, dayRaw] = dateKey.split('-');
    const year = Number(yearRaw);
    const month = Number(monthRaw);
    const day = Number(dayRaw);

    return new Date(Date.UTC(year, month - 1, day));
  }

  private shiftDateKey(dateKey: string, dayDelta: number): string {
    const base = this.dateKeyToUtcDate(dateKey);
    base.setUTCDate(base.getUTCDate() + dayDelta);
    return base.toISOString().slice(0, 10);
  }

  private async buildLoyaltySnapshot(
    memberId: string,
    tx: Prisma.TransactionClient | PrismaService,
  ) {
    const usageTransactions = await tx.memberTransaction.findMany({
      where: {
        memberId,
        createdBy: LOYALTY_USAGE_CREATED_BY,
        playSecondsDelta: {
          lt: 0,
        },
      },
      select: {
        playSecondsDelta: true,
        createdAt: true,
      },
    });

    const redeemAggregate = await tx.memberTransaction.aggregate({
      _sum: {
        playSecondsDelta: true,
      },
      where: {
        memberId,
        note: {
          startsWith: LOYALTY_REDEEM_NOTE_PREFIX,
        },
        playSecondsDelta: {
          gt: 0,
        },
      },
    });

    const bonusAggregate = await tx.memberTransaction.aggregate({
      _sum: {
        playSecondsDelta: true,
      },
      where: {
        memberId,
        OR: [
          { note: { startsWith: 'MISSION_REWARD' } },
          { note: { startsWith: 'LOYALTY_DAILY_CHECKIN' } },
          { note: { startsWith: 'REFERRAL_REWARD' } },
          { note: { startsWith: 'HORSE_RACE_REWARD' } },
          { note: { startsWith: 'HORSE_RACE_WIN' } },
        ],
        playSecondsDelta: {
          gt: 0,
        },
      },
    });

    const loyaltySettings = await this.getLoyaltySettingsItem(tx);
    let currentMinutesPerPoint = loyaltySettings.minutesPerPoint;

    const member = await tx.member.findUnique({
      where: { id: memberId },
      select: { totalTopup: true },
    });

    if (member) {
      const rankConfigs = await tx.loyaltyRankConfig.findMany({
        orderBy: { minTopup: 'desc' },
      });
      const memberRank = rankConfigs.find(
        (r) => Number(member.totalTopup) >= Number(r.minTopup)
      );
      if (memberRank && memberRank.minutesPerPoint > 0) {
        currentMinutesPerPoint = memberRank.minutesPerPoint;
      }
    }

    const currentSecondsPerPoint = currentMinutesPerPoint * 60;
    const redeemSecondsPerPoint = loyaltySettings.pointsToMinutes * 60;

    let consumedSeconds = 0;
    let totalWeightedSeconds = 0;
    for (const transaction of usageTransactions) {
      const seconds = Math.abs(transaction.playSecondsDelta);
      consumedSeconds += seconds;

      const txDay = transaction.createdAt.getDay(); // 0 is Sunday, 6 is Saturday
      const isWeekend = txDay === 0 || txDay === 6;
      const multiplier = isWeekend ? loyaltySettings.weekendMultiplier : loyaltySettings.weekdayMultiplier;
      totalWeightedSeconds += seconds * multiplier;
    }

    totalWeightedSeconds = Math.round(totalWeightedSeconds);

    const redeemedSeconds = Math.max(0, redeemAggregate._sum.playSecondsDelta ?? 0);
    const bonusSeconds = Math.max(0, bonusAggregate._sum.playSecondsDelta ?? 0);
    const bonusPoints = Math.floor(bonusSeconds / currentSecondsPerPoint);

    const earnedPoints = Math.floor(totalWeightedSeconds / currentSecondsPerPoint) + bonusPoints;
    const redeemedPoints = Math.floor(redeemedSeconds / redeemSecondsPerPoint);
    const availablePoints = Math.max(0, earnedPoints - redeemedPoints);
    const progressSeconds = totalWeightedSeconds % currentSecondsPerPoint;

    return {
      availablePoints,
      earnedPoints,
      redeemedPoints,
      consumedSeconds,
      progressSeconds,
      progressMinutes: Number((progressSeconds / 60).toFixed(2)),
      minutesPerPoint: currentMinutesPerPoint,
      nextPointInSeconds:
        progressSeconds === 0
          ? currentSecondsPerPoint
          : currentSecondsPerPoint - progressSeconds,
      nextPointInMinutes:
        progressSeconds === 0
          ? currentMinutesPerPoint
          : Number(((currentSecondsPerPoint - progressSeconds) / 60).toFixed(2)),
    };
  }

  private async getSpinPrizeTable(
    tx?: Prisma.TransactionClient,
  ): Promise<SpinPrizeItem[]> {
    const prisma = tx ?? this.prisma;
    const setting = await prisma.appSetting.findUnique({
      where: { key: LOYALTY_SPIN_CONFIG_KEY },
    });

    if (!setting?.value) {
      return DEFAULT_SPIN_PRIZE_TABLE.map((item) => ({ ...item }));
    }

    try {
      const raw = JSON.parse(setting.value) as unknown;
      return this.normalizeSpinPrizeTable(raw);
    } catch {
      return DEFAULT_SPIN_PRIZE_TABLE.map((item) => ({ ...item }));
    }
  }

  private normalizeSpinPrizeTable(raw: unknown): SpinPrizeItem[] {
    if (!Array.isArray(raw)) {
      throw new BadRequestException('Cau hinh vong quay khong hop le');
    }

    if (raw.length === 0) {
      throw new BadRequestException('Cau hinh vong quay khong duoc rong');
    }

    const incomingMap = new Map<number, number>();
    for (const entry of raw) {
      if (!entry || typeof entry !== 'object') {
        throw new BadRequestException('Cau hinh vong quay khong hop le');
      }

      const minutes = Number((entry as { minutes?: unknown }).minutes);
      const chance = Number((entry as { chance?: unknown }).chance);

      if (!Number.isFinite(minutes) || !Number.isInteger(minutes) || minutes < 0 || minutes > 1000) {
        throw new BadRequestException('Gia tri minutes khong hop le');
      }
      if (!Number.isFinite(chance) || chance < 0 || chance > 100) {
        throw new BadRequestException('Gia tri chance khong hop le');
      }
      if (incomingMap.has(minutes)) {
        throw new BadRequestException(`Moc ${minutes}p bi trung lap`);
      }

      incomingMap.set(minutes, Number(chance.toFixed(4)));
    }

    return Array.from(incomingMap.entries())
      .sort((a, b) => a[0] - b[0])
      .map(([minutes, chance]) => ({
        minutes,
        chance,
        label: `${minutes}p`,
      }));
  }

  private toTransactionItem(item: MemberTransaction) {
    return {
      id: item.id,
      memberId: item.memberId,
      type: item.type,
      amountDelta: Number(item.amountDelta),
      playSecondsDelta: item.playSecondsDelta,
      createdBy: item.createdBy,
      note: item.note,
      createdAt: item.createdAt.toISOString(),
    };
  }

  private roundMoney(value: number): number {
    if (!Number.isFinite(value) || value <= 0) {
      throw new BadRequestException('Gia tri tien khong hop le');
    }

    return Math.round(value * 100) / 100;
  }

  private roundMoneyAllowNegative(value: number): number {
    if (!Number.isFinite(value) || value === 0) {
      throw new BadRequestException('Gia tri tien khong hop le');
    }

    return Math.round(value * 100) / 100;
  }

  private roundMoneyZeroAllowed(value: number): number {
    if (!Number.isFinite(value) || value < 0) {
      throw new BadRequestException('Gia tri tien khong hop le');
    }

    return Math.round(value * 100) / 100;
  }

  private roundMoneyAllowZero(value: number): number {
    if (!Number.isFinite(value)) {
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
    const activePcs = await this.prisma.pc.findMany({
      where: excludePcId
        ? {
          status: PcStatus.IN_USE,
          id: {
            not: excludePcId,
          },
        }
        : {
          status: PcStatus.IN_USE,
        },
      select: {
        id: true,
        name: true,
        agentId: true,
        eventsLog: {
          where: {
            eventType: {
              in: [...ACTIVE_PRESENCE_EVENT_TYPES],
            },
          },
          orderBy: {
            createdAt: 'desc',
          },
          take: 1,
          select: {
            eventType: true,
            payload: true,
          },
        },
      },
    });

    for (const pc of activePcs) {
      const latestPresence = pc.eventsLog[0];
      if (!latestPresence || latestPresence.eventType !== 'member.pc.presence') {
        continue;
      }

      const activeMemberId = this.extractActiveMemberId(latestPresence.payload);
      if (activeMemberId === memberId) {
        return {
          pcId: pc.id,
          pcName: pc.name,
          agentId: pc.agentId,
        };
      }
    }

    return null;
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

  private async logMemberTransferEvent(
    result: {
      sourceMember: ReturnType<MembersService['toMemberItem']>;
      targetMember: ReturnType<MembersService['toMemberItem']>;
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

  private async applyVipTimeDiscount(
    tx: Prisma.TransactionClient,
    memberId: string,
    secondsDelta: number,
    note: string,
    createdBy: string,
  ): Promise<void> {
    const member = await tx.member.findUnique({
      where: { id: memberId },
      select: { playSeconds: true },
    });
    if (!member) {
      return;
    }

    const currentPlaySeconds = Math.max(0, Number(member.playSeconds ?? 0));
    const nextPlaySeconds = Math.max(0, currentPlaySeconds + secondsDelta);
    const appliedDelta = nextPlaySeconds - currentPlaySeconds;

    await tx.member.update({
      where: { id: memberId },
      data: { playSeconds: nextPlaySeconds },
    });

    await tx.memberTransaction.create({
      data: {
        memberId,
        type: MemberTransactionType.ADJUSTMENT,
        amountDelta: 0,
        playSecondsDelta: appliedDelta,
        note: `${note} (VIP: update playSeconds ${appliedDelta > 0 ? '+' : ''}${appliedDelta}s; never shift session startedAt)`,
        createdBy,
      },
    });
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

  async updatePromoPlayTimeMode(memberId: string, usePromoPlayTime: boolean) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) throw new NotFoundException('Member not found');

    await this.prisma.member.update({
      where: { id: memberId },
      data: { usePromoPlayTime },
    });

    const rankConfigs = await this.prisma.loyaltyRankConfig.findMany({
      orderBy: { minTopup: 'desc' },
    });
    const updatedMember = await this.prisma.member.findUnique({ where: { id: memberId } });
    const memberItem = this.toMemberItem(
      updatedMember!,
      this.calculateRankName(Number(updatedMember!.totalTopup), rankConfigs),
    );
    await this.emitMemberAccountChanged(memberItem, 'UPDATE_PROMO_PLAY_TIME_MODE', 'client');

    return {
      success: true,
      member: memberItem,
    };
  }

  async redeemPromoPlayTime(memberId: string, payload: RedeemPromoTimeDto) {
    const { redeemSeconds } = payload;
    if (redeemSeconds <= 0) {
      throw new BadRequestException('Số giây quy đổi phải lớn hơn 0');
    }

    const result = await this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) throw new NotFoundException('Khong tim thay hoi vien');

      const currentPlaySeconds = Number(member.playSeconds || 0);
      if (redeemSeconds > currentPlaySeconds) {
        throw new BadRequestException('Số giờ khuyến mãi không đủ để quy đổi');
      }

      // Calculate equivalent monetary value of redeemSeconds
      const defaultGroup = await tx.pcGroup.findFirst({
        where: { isDefault: true },
      });
      const baseRate = Number(
        defaultGroup?.memberHourlyRate ??
        defaultGroup?.hourlyRate ??
        12000,
      );
      const hourlyRate = await this.getEffectiveHourlyRate(baseRate);
      const pricePerSecond = Number(hourlyRate) / 3600;
      const isVip = member.memberType === 'VIP';

      let activeSessionResetSeconds = 0;
      if (isVip) {
        const activePc = await this.findMemberActivePc(memberId);
        if (activePc) {
          const activeSession = await tx.session.findFirst({
            where: {
              pcId: activePc.pcId,
              status: 'ACTIVE',
            },
            orderBy: { startedAt: 'desc' },
          });

          if (activeSession) {
            const elapsed = Math.max(
              0,
              Math.floor(
                (Date.now() - activeSession.startedAt.getTime()) / 1000,
              ),
            );
            const secondsToReset = Math.min(redeemSeconds, elapsed);
            if (secondsToReset > 0) {
              const newStartedAt = new Date(
                activeSession.startedAt.getTime() + secondsToReset * 1000,
              );
              await tx.session.update({
                where: { id: activeSession.id },
                data: {
                  startedAt: newStartedAt,
                },
              });
              activeSessionResetSeconds = secondsToReset;
            }
          }
        }
      }

      // If VIP member used seconds to reset session elapsed time, balance is not incremented for those reset seconds
      const secondsForBalance = isVip
        ? Math.max(0, redeemSeconds - activeSessionResetSeconds)
        : redeemSeconds;
      const amountCredit = Math.round(secondsForBalance * pricePerSecond);

      const updatedMember = await tx.member.update({
        where: { id: memberId },
        data: {
          playSeconds: { decrement: redeemSeconds },
          ...(amountCredit > 0 ? { balance: { increment: amountCredit } } : {}),
        },
      });

      const minutes = Math.round(redeemSeconds / 60);
      const resetMinutes = Math.round(activeSessionResetSeconds / 60);
      const defaultNote = isVip
        ? activeSessionResetSeconds > 0
          ? `Đổi ${minutes} phút KM (VIP cấn trừ ${resetMinutes} phút đã chơi)`
          : `Đổi ${minutes} phút KM (VIP cấn trừ)`
        : `Đổi ${minutes} phút KM (+${amountCredit.toLocaleString('vi-VN')} VND vào TK chính)`;
      const note = payload.note?.trim() || defaultNote;

      await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: amountCredit,
          playSecondsDelta: -redeemSeconds,
          note,
          createdBy: payload.createdBy?.trim() || 'client.session',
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
        memberItem,
        redeemedSeconds: redeemSeconds,
        creditedAmount: amountCredit,
        activeSessionResetSeconds,
      };
    });

    await this.emitMemberAccountChanged(result.memberItem, 'REDEEM_PROMO_PLAY_TIME', 'client');

    if (result.activeSessionResetSeconds > 0) {
      const activePc = await this.findMemberActivePc(memberId);
      if (activePc) {
        const billingInfo = await this.pcsService.getActiveSessionBillingForPc(activePc.pcId);
        if (billingInfo) {
          this.realtime.emitToAgent(activePc.agentId, 'session.billing.updated', {
            ...billingInfo,
            serverTime: new Date().toISOString(),
          });
        }
      }
    }

    return {
      success: true,
      member: result.memberItem,
      redeemedSeconds: result.redeemedSeconds,
      creditedAmount: result.creditedAmount,
    };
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

  async getLeaderboard(period: string = 'all', currentMemberId?: string) {
    const now = new Date();
    let startDate: Date | undefined;
    if (period === 'week') {
      const d = new Date(now);
      const day = d.getDay();
      const diff = d.getDate() - day + (day === 0 ? -6 : 1);
      d.setDate(diff);
      d.setHours(0, 0, 0, 0);
      startDate = d;
    } else if (period === 'month') {
      startDate = new Date(now.getFullYear(), now.getMonth(), 1, 0, 0, 0, 0);
    }

    const rankConfigs = await this.getLoyaltyRanks();
    const loyaltySettings = await this.getLoyaltySettingsItem();

    let memberStats: Array<{
      memberId: string;
      username: string;
      avatarId: string | null;
      rankName: string;
      points: number;
      playHours: number;
    }> = [];

    if (startDate) {
      // Find all usage transactions in this period
      const txs = await this.prisma.memberTransaction.findMany({
        where: {
          createdAt: { gte: startDate },
          createdBy: LOYALTY_USAGE_CREATED_BY,
          playSecondsDelta: { lt: 0 },
        },
        select: {
          memberId: true,
          playSecondsDelta: true,
        },
      });

      const statsMap = new Map<string, { playSeconds: number }>();
      for (const tx of txs) {
        const current = statsMap.get(tx.memberId) || { playSeconds: 0 };
        current.playSeconds += Math.abs(tx.playSecondsDelta);
        statsMap.set(tx.memberId, current);
      }

      // Bonus transactions in this period
      const bonusTxs = await this.prisma.memberTransaction.findMany({
        where: {
          createdAt: { gte: startDate },
          OR: [
            { note: { startsWith: 'MISSION_REWARD' } },
            { note: { startsWith: 'LOYALTY_DAILY_CHECKIN' } },
            { note: { startsWith: 'REFERRAL_REWARD' } },
            { note: { startsWith: 'HORSE_RACE_REWARD' } },
            { note: { startsWith: 'HORSE_RACE_WIN' } },
          ],
          playSecondsDelta: { gt: 0 },
        },
        select: {
          memberId: true,
          playSecondsDelta: true,
        },
      });

      const bonusMap = new Map<string, number>();
      for (const b of bonusTxs) {
        bonusMap.set(b.memberId, (bonusMap.get(b.memberId) || 0) + b.playSecondsDelta);
      }

      // Candidate member IDs: anyone with usage or bonus in period, plus currentMemberId
      const candidateIds = new Set<string>([...statsMap.keys(), ...bonusMap.keys()]);
      if (currentMemberId) {
        candidateIds.add(currentMemberId);
      }

      // If fewer than 20 candidates, pad with top active members
      if (candidateIds.size < 20) {
        const padMembers = await this.prisma.member.findMany({
          where: { isActive: true, memberType: 'REGULAR' },
          orderBy: { totalTopup: 'desc' },
          take: 20 - candidateIds.size,
          select: { id: true },
        });
        for (const pm of padMembers) {
          candidateIds.add(pm.id);
        }
      }

      const members = await this.prisma.member.findMany({
        where: {
          id: { in: Array.from(candidateIds) },
          isActive: true,
        },
        select: {
          id: true,
          username: true,
          avatarId: true,
          totalTopup: true,
        },
      });

      for (const m of members) {
        const stats = statsMap.get(m.id) || { playSeconds: 0 };
        const playHours = Number((stats.playSeconds / 3600).toFixed(1));
        const rankName = this.calculateRankName(Number(m.totalTopup), rankConfigs);
        const minutesPerPoint = rankConfigs.find(r => r.rankName === rankName)?.minutesPerPoint || loyaltySettings.minutesPerPoint || 15;
        const secondsPerPoint = minutesPerPoint * 60;
        const bonusSecs = bonusMap.get(m.id) || 0;
        const bonusPts = Math.floor(bonusSecs / secondsPerPoint);
        const points = Math.floor(stats.playSeconds / secondsPerPoint) + bonusPts;

        memberStats.push({
          memberId: m.id,
          username: (m.username || '').toUpperCase(),
          avatarId: m.avatarId,
          rankName,
          points,
          playHours,
        });
      }
    } else {
      // All-time leaderboard:
      // Fetch members with usage or topup, and ALWAYS include currentMemberId
      const members = await this.prisma.member.findMany({
        where: {
          isActive: true,
          memberType: 'REGULAR',
        },
        select: {
          id: true,
          username: true,
          avatarId: true,
          totalTopup: true,
          totalUsageSeconds: true,
        },
        orderBy: { totalTopup: 'desc' },
      });

      // Batch aggregate usage transactions (if any)
      const usageSums = await this.prisma.memberTransaction.groupBy({
        by: ['memberId'],
        where: {
          createdBy: LOYALTY_USAGE_CREATED_BY,
          playSecondsDelta: { lt: 0 },
        },
        _sum: { playSecondsDelta: true },
      });
      const usageMap = new Map<string, number>();
      for (const u of usageSums) {
        usageMap.set(u.memberId, Math.abs(u._sum.playSecondsDelta || 0));
      }

      // Batch aggregate bonus transactions
      const bonusSums = await this.prisma.memberTransaction.groupBy({
        by: ['memberId'],
        where: {
          OR: [
            { note: { startsWith: 'MISSION_REWARD' } },
            { note: { startsWith: 'LOYALTY_DAILY_CHECKIN' } },
            { note: { startsWith: 'REFERRAL_REWARD' } },
            { note: { startsWith: 'HORSE_RACE_REWARD' } },
            { note: { startsWith: 'HORSE_RACE_WIN' } },
          ],
          playSecondsDelta: { gt: 0 },
        },
        _sum: { playSecondsDelta: true },
      });
      const bonusMap = new Map<string, number>();
      for (const b of bonusSums) {
        bonusMap.set(b.memberId, b._sum.playSecondsDelta || 0);
      }

      // Batch aggregate redeemed transactions
      const redeemSums = await this.prisma.memberTransaction.groupBy({
        by: ['memberId'],
        where: {
          note: { startsWith: LOYALTY_REDEEM_NOTE_PREFIX },
          playSecondsDelta: { gt: 0 },
        },
        _sum: { playSecondsDelta: true },
      });
      const redeemMap = new Map<string, number>();
      for (const r of redeemSums) {
        redeemMap.set(r.memberId, r._sum.playSecondsDelta || 0);
      }

      const redeemSecondsPerPoint = (loyaltySettings.pointsToMinutes || 1) * 60;

      for (const m of members) {
        const rankName = this.calculateRankName(Number(m.totalTopup), rankConfigs);
        const minutesPerPoint = rankConfigs.find(r => r.rankName === rankName)?.minutesPerPoint || loyaltySettings.minutesPerPoint || 15;
        const secondsPerPoint = minutesPerPoint * 60;

        const recordedUsage = usageMap.get(m.id) || 0;
        const totalSeconds = Math.max(m.totalUsageSeconds || 0, recordedUsage);
        const playHours = Number((totalSeconds / 3600).toFixed(1));

        const bonusSecs = bonusMap.get(m.id) || 0;
        const bonusPts = Math.floor(bonusSecs / secondsPerPoint);
        const earnedPoints = Math.floor(totalSeconds / secondsPerPoint) + bonusPts;
        const redeemedSecs = redeemMap.get(m.id) || 0;
        const redeemedPts = Math.floor(redeemedSecs / redeemSecondsPerPoint);
        const points = Math.max(0, earnedPoints - redeemedPts);

        memberStats.push({
          memberId: m.id,
          username: (m.username || '').toUpperCase(),
          avatarId: m.avatarId,
          rankName,
          points,
          playHours,
        });
      }
    }

    const byPoints = [...memberStats].sort((a, b) => b.points - a.points || b.playHours - a.playHours || a.username.localeCompare(b.username));
    const byPlaytime = [...memberStats].sort((a, b) => b.playHours - a.playHours || b.points - a.points || a.username.localeCompare(b.username));

    const topPoints = byPoints.slice(0, 15).map((m, index) => ({
      rank: index + 1,
      memberId: m.memberId,
      username: m.username,
      avatarId: m.avatarId,
      rankName: m.rankName,
      value: m.points,
      displayValue: `${m.points.toLocaleString()} điểm`,
      isCurrentUser: Boolean(currentMemberId && m.memberId === currentMemberId),
    }));

    const topPlaytime = byPlaytime.slice(0, 15).map((m, index) => ({
      rank: index + 1,
      memberId: m.memberId,
      username: m.username,
      avatarId: m.avatarId,
      rankName: m.rankName,
      value: m.playHours,
      displayValue: `${m.playHours.toLocaleString()} giờ`,
      isCurrentUser: Boolean(currentMemberId && m.memberId === currentMemberId),
    }));

    let currentUserRank = {
      pointsRank: 0,
      playtimeRank: 0,
      pointsValue: 0,
      playtimeValue: 0,
    };

    if (currentMemberId) {
      const pIdx = byPoints.findIndex((m) => m.memberId === currentMemberId);
      const tIdx = byPlaytime.findIndex((m) => m.memberId === currentMemberId);
      const currentStat = memberStats.find((m) => m.memberId === currentMemberId);
      currentUserRank = {
        pointsRank: pIdx >= 0 ? pIdx + 1 : 0,
        playtimeRank: tIdx >= 0 ? tIdx + 1 : 0,
        pointsValue: currentStat?.points ?? 0,
        playtimeValue: currentStat?.playHours ?? 0,
      };
    }

    return {
      topPoints,
      topPlaytime,
      currentUserRank,
    };
  }

  async getMemberDailyMissions(memberId: string) {
    const member = await this.prisma.member.findUnique({
      where: { id: memberId },
    });
    if (!member) {
      throw new NotFoundException('Không tìm thấy hội viên');
    }

    const todayKey = this.getDateKeyInTimeZone();
    const startOfTodayVn = new Date(`${todayKey}T00:00:00+07:00`);
    const endOfTodayVn = new Date(`${todayKey}T23:59:59.999+07:00`);

    const usageTxs = await this.prisma.memberTransaction.findMany({
      where: {
        memberId,
        createdBy: LOYALTY_USAGE_CREATED_BY,
        playSecondsDelta: { lt: 0 },
        createdAt: { gte: startOfTodayVn, lte: endOfTodayVn },
        NOT: {
          note: {
            startsWith: 'MISSION_REWARD:',
          },
        },
      },
      select: { playSecondsDelta: true },
    });
    const totalUsageSecs = usageTxs.reduce((sum, tx) => sum + Math.abs(tx.playSecondsDelta), 0);
    const playedMinutesToday = Math.floor(totalUsageSecs / 60);

    const todayDateValue = this.dateKeyToUtcDate(todayKey);
    const checkinCount = await this.prisma.memberDailyCheckin.count({
      where: {
        memberId,
        checkinDate: todayDateValue,
      },
    });

    const spinCount = await this.prisma.memberTransaction.count({
      where: {
        memberId,
        note: {
          startsWith: 'LUCKY_SPIN:',
        },
        createdAt: { gte: startOfTodayVn, lte: endOfTodayVn },
      },
    });

    const claimedTxs = await this.prisma.memberTransaction.findMany({
      where: {
        memberId,
        note: {
          startsWith: 'MISSION_REWARD:',
        },
        createdAt: { gte: startOfTodayVn, lte: endOfTodayVn },
      },
      select: { note: true, playSecondsDelta: true },
    });

    const claimedMissionIds = new Set<string>();
    let totalEarnedToday = 0;
    const loyaltySettings = await this.getLoyaltySettingsItem();
    const secondsPerPoint = (loyaltySettings.minutesPerPoint || 15) * 60;

    for (const tx of claimedTxs) {
      if (tx.note) {
        const parts = tx.note.split(':');
        if (parts.length >= 2) {
          claimedMissionIds.add(parts[1]);
        }
      }
      const pts = Math.round(Math.abs(tx.playSecondsDelta) / (secondsPerPoint || 900));
      totalEarnedToday += pts;
    }

    const missions = DAILY_MISSIONS_CONFIG.map((cfg) => {
      let currentValue = 0;
      if (cfg.id === 'play_2h') currentValue = playedMinutesToday;
      else if (cfg.id === 'daily_checkin') currentValue = checkinCount;
      else if (cfg.id === 'lucky_spin') currentValue = spinCount;

      const isCompleted = currentValue >= cfg.targetValue;
      const isClaimed = claimedMissionIds.has(cfg.id);

      return {
        id: cfg.id,
        name: cfg.name,
        description: cfg.description,
        icon: cfg.icon,
        targetValue: cfg.targetValue,
        currentValue: Math.min(currentValue, cfg.targetValue),
        rewardPoints: cfg.rewardPoints,
        isCompleted,
        isClaimed,
      };
    });

    return {
      missions,
      totalEarnedToday,
      todayDateKey: todayKey,
    };
  }

  async claimDailyMission(memberId: string, missionId: string) {
    const config = DAILY_MISSIONS_CONFIG.find((m) => m.id === missionId);
    if (!config) {
      throw new BadRequestException('Nhiệm vụ không tồn tại');
    }

    const enabled = await this.getLoyaltyFeatureEnabled();
    if (!enabled) {
      throw new BadRequestException('Tính năng điểm tích lũy đang tắt');
    }

    const todayKey = this.getDateKeyInTimeZone();

    return this.prisma.$transaction(async (tx) => {
      const member = await tx.member.findUnique({ where: { id: memberId } });
      if (!member) {
        throw new NotFoundException('Không tìm thấy hội viên');
      }

      const noteKey = `MISSION_REWARD:${missionId}:${todayKey}`;
      const existing = await tx.memberTransaction.findFirst({
        where: {
          memberId,
          note: noteKey,
        },
      });
      if (existing) {
        throw new BadRequestException('Bạn đã nhận thưởng nhiệm vụ này hôm nay rồi');
      }

      const status = await this.getMemberDailyMissions(memberId);
      const missionStatus = status.missions.find((m) => m.id === missionId);
      if (!missionStatus || !missionStatus.isCompleted) {
        throw new BadRequestException('Bạn chưa hoàn thành nhiệm vụ này');
      }

      const loyaltySettings = await this.getLoyaltySettingsItem(tx);
      const secondsToReward = config.rewardPoints * loyaltySettings.minutesPerPoint * 60;

      if (member.memberType === 'VIP') {
        await this.applyVipTimeDiscount(tx, memberId, secondsToReward, noteKey, LOYALTY_USAGE_CREATED_BY);
      } else {
        await tx.member.update({
          where: { id: memberId },
          data: { playSeconds: { increment: secondsToReward } },
        });
        await tx.memberTransaction.create({
          data: {
            memberId,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta: 0,
            playSecondsDelta: -secondsToReward,
            note: noteKey,
            createdBy: LOYALTY_USAGE_CREATED_BY,
          },
        });
      }

      const loyalty = await this.buildLoyaltySnapshot(memberId, tx);

      return {
        success: true,
        rewardPoints: config.rewardPoints,
        rewardSeconds: secondsToReward,
        loyalty,
      };
    });
  }

  async importGcafe(
    file?: { buffer: Buffer; originalname: string },
    filePath?: string,
    mode: 'merge' | 'replace' = 'merge',
  ) {
    let sourcePath = filePath?.trim() || '';

    // Validate file extension strictly (.gbsdat only)
    if (file && file.originalname) {
      const ext = path.extname(file.originalname).toLowerCase();
      if (ext !== '.gbsdat') {
        throw new BadRequestException(
          'Định dạng tệp không hợp lệ! Hệ thống chỉ chấp nhận tệp sao lưu GCafe có đuôi mở rộng là .gbsdat (Ví dụ: Main.gbsdat).'
        );
      }
    } else if (sourcePath) {
      const ext = path.extname(sourcePath).toLowerCase();
      if (ext !== '.gbsdat') {
        throw new BadRequestException(
          'Định dạng tệp không hợp lệ! Hệ thống chỉ chấp nhận tệp sao lưu GCafe có đuôi mở rộng là .gbsdat (Ví dụ: Main.gbsdat).'
        );
      }
    } else {
      throw new BadRequestException('Vui lòng chọn tệp Main.gbsdat để tải lên.');
    }

    // Check dumper tools directory
    const candidates = [
      path.resolve(process.cwd(), 'tools/gcafe-dumper'),
      path.resolve(__dirname, '../../tools/gcafe-dumper'),
      path.resolve(__dirname, '../../../tools/gcafe-dumper'),
      'I:\\servermanagerbilling\\backend\\tools\\gcafe-dumper',
      'I:\\servermanagerbilling\\release\\backend\\tools\\gcafe-dumper',
    ];
    let dumperDir = candidates.find((d) => fs.existsSync(path.join(d, 'console.exe')));
    if (!dumperDir) {
      throw new BadRequestException('Không tìm thấy bộ công cụ giải mã GCafe (console.exe)');
    }

    // Prepare temp work dir
    const workDir = fs.mkdtempSync(path.join(os.tmpdir(), 'gcafe-import-'));
    const dbDir = path.join(workDir, 'Database');
    fs.mkdirSync(dbDir, { recursive: true });
    const targetGbsdat = path.join(dbDir, 'Main.gbsdat');

    try {
      if (file && file.buffer) {
        fs.writeFileSync(targetGbsdat, file.buffer);
      } else if (sourcePath) {
        if (!fs.existsSync(sourcePath)) {
          throw new BadRequestException(`Tệp không tồn tại: ${sourcePath}`);
        }
        fs.copyFileSync(sourcePath, targetGbsdat);
      }

      // Configure server.ini for dumper
      const iniContent = `[General]\nNation=VN\nDataFolder=${workDir.replace(/\\/g, '/')}\nPcDisplayMode=3\n`;
      fs.writeFileSync(path.join(dumperDir, 'server.ini'), iniContent, 'utf8');

      // Export members CSV
      const outFile = `members_${Date.now()}.csv`;
      const sql = `SELECT u.id, u.name as username, u.firstName, u.money, u.freeMoney, u.topupAmount, u.usedAmount, u.usedMinutes, u.mrLoginTime, u.enabled, ud.phone, ud.NRIC, ud.bonusPoint FROM Users u LEFT JOIN UserDetails ud ON u.id = ud.accId WHERE u.groupid = 2 ORDER BY u.id ASC`.replace(/\s+/g, ' ').trim();

      try {
        execSync(`console.exe -n Main.gbsdat -c "${sql}" -f ${outFile}`, {
          cwd: dumperDir,
          stdio: 'pipe',
        });
      } catch {
        // console.exe returns code 1 even on success
      }

      const outCsvPath = path.join(dumperDir, outFile);
      if (!fs.existsSync(outCsvPath)) {
        throw new BadRequestException('Không thể đọc dữ liệu từ file GCafe (có thể file bị lỗi hoặc sai định dạng Main.gbsdat).');
      }

      const rawCsv = fs.readFileSync(outCsvPath, 'utf8');
      try { fs.unlinkSync(outCsvPath); } catch {}

      // Parse CSV
      const lines = rawCsv.split(/\r?\n/).filter((l) => l.trim().length > 0);
      if (lines.length < 2) {
        throw new BadRequestException('File không chứa dữ liệu hội viên nào.');
      }

      const headers = lines[0].split(',').map((h) => h.replace(/^"|"$/g, '').trim());
      const rawRows: Record<string, string>[] = [];

      for (let i = 1; i < lines.length; i++) {
        const line = lines[i];
        const values: string[] = [];
        let current = '';
        let inQuotes = false;

        for (let c = 0; c < line.length; c++) {
          const char = line[c];
          if (char === '"') {
            inQuotes = !inQuotes;
          } else if (char === ',' && !inQuotes) {
            values.push(current.replace(/^"|"$/g, '').trim());
            current = '';
          } else {
            current += char;
          }
        }
        values.push(current.replace(/^"|"$/g, '').trim());

        if (values.length >= headers.length) {
          const row: Record<string, string> = {};
          headers.forEach((h, idx) => {
            row[h] = values[idx] || '';
          });
          rawRows.push(row);
        }
      }

      // Aggregate & Deduplicate
      const memberMap = new Map<string, {
        username: string;
        fullName: string;
        phone: string | null;
        identityNumber: string | null;
        totalMoney: number;
        totalTopup: number;
        totalUsedMinutes: number;
        lastLoginTime: number;
      }>();

      for (const r of rawRows) {
        const rawUsername = (r.username || '').trim();
        if (!rawUsername) continue;
        const lowerKey = rawUsername.toLowerCase();
        const money = parseFloat(r.money) || 0;
        const topupAmount = parseFloat(r.topupAmount) || 0;
        const usedMinutes = parseInt(r.usedMinutes, 10) || 0;
        const mrLoginTime = parseInt(r.mrLoginTime, 10) || 0;
        const phone = (r.phone || '').trim() || null;
        const nric = (r.NRIC || '').trim() || null;
        const fullName = (r.firstName || '').trim() || rawUsername;

        if (!memberMap.has(lowerKey)) {
          memberMap.set(lowerKey, {
            username: rawUsername,
            fullName,
            phone,
            identityNumber: nric,
            totalMoney: money,
            totalTopup: topupAmount,
            totalUsedMinutes: usedMinutes,
            lastLoginTime: mrLoginTime,
          });
        } else {
          const existing = memberMap.get(lowerKey)!;
          existing.totalMoney += money;
          existing.totalTopup += topupAmount;
          existing.totalUsedMinutes += usedMinutes;
          if (mrLoginTime > existing.lastLoginTime) existing.lastLoginTime = mrLoginTime;
          if (phone && !existing.phone) existing.phone = phone;
          if (nric && !existing.identityNumber) existing.identityNumber = nric;
          if (fullName && fullName !== rawUsername && existing.fullName === existing.username) {
            existing.fullName = fullName;
          }
        }
      }

      // If replace mode is requested: completely clean existing members & related records
      if (mode === 'replace') {
        await this.prisma.member.updateMany({
          data: { referredById: null },
        });
        await this.prisma.memberDailyCheckin.deleteMany({});
        await this.prisma.memberTransaction.deleteMany({});
        await this.prisma.member.deleteMany({});
      }

      // Check existing members in DB
      const currentDbMembers = mode === 'replace' ? [] : await this.prisma.member.findMany({
        select: {
          id: true,
          username: true,
          balance: true,
          totalTopup: true,
          totalUsageSeconds: true,
          phone: true,
          identityNumber: true,
        },
      });
      const dbMap = new Map(currentDbMembers.map((m) => [m.username.toLowerCase(), m]));

      // Get referral codes
      const existingCodes = await this.prisma.member.findMany({ select: { referralCode: true } });
      const usedReferralCodes = new Set(existingCodes.map((c) => c.referralCode).filter(Boolean));

      const getUniqueCode = (): string => {
        while (true) {
          const code = randomBytes(4).toString('hex').toUpperCase();
          if (!usedReferralCodes.has(code)) {
            usedReferralCodes.add(code);
            return code;
          }
        }
      };

      let createdCount = 0;
      let mergedCount = 0;
      let skippedPurgedCount = 0;
      let totalBalanceImported = 0;

      const sixMonthsAgoMs = Date.now() - 180 * 24 * 60 * 60 * 1000;

      for (const item of memberMap.values()) {
        const cleanBalance = item.totalMoney >= 1 ? Math.round(item.totalMoney) : 0;
        const cleanTopup = Math.round(item.totalTopup);
        const cleanUsageSeconds = item.totalUsedMinutes * 60;

        // Tầng check: Hội viên không đăng nhập trong vòng 6 tháng VÀ có số dư < 500 VÀ tổng nạp < 100.000 -> loại bỏ khỏi hệ thống
        const isInactive6Months = item.lastLoginTime <= 0 || (item.lastLoginTime * 1000) < sixMonthsAgoMs;
        const isLowBalance = cleanBalance < 500;
        const isLowTopup = cleanTopup < 100000;

        if (isInactive6Months && isLowBalance && isLowTopup) {
          skippedPurgedCount++;
          continue;
        }

        totalBalanceImported += cleanBalance;

        const lower = item.username.toLowerCase();
        if (dbMap.has(lower)) {
          // Merge
          const existing = dbMap.get(lower)!;
          const newBalance = Number(existing.balance) + cleanBalance;
          const newTopup = Number(existing.totalTopup) + cleanTopup;
          const newUsage = Number(existing.totalUsageSeconds) + cleanUsageSeconds;

          await this.prisma.member.update({
            where: { id: existing.id },
            data: {
              balance: newBalance,
              totalTopup: newTopup,
              totalUsageSeconds: newUsage,
              phone: existing.phone || item.phone,
              identityNumber: existing.identityNumber || item.identityNumber,
            },
          });

          if (cleanBalance > 0) {
            await this.prisma.memberTransaction.create({
              data: {
                memberId: existing.id,
                type: MemberTransactionType.ADJUSTMENT,
                amountDelta: cleanBalance,
                note: `Cộng dồn số dư chuyển đổi từ GCafe (${cleanBalance.toLocaleString('vi-VN')} đ)`,
                createdBy: 'GCafe Migration',
              },
            });
          }
          mergedCount++;
        } else {
          // Create new
          const randomPass = randomBytes(8).toString('hex');
          const passwordHash = await bcrypt.hash(randomPass, 10);
          const referralCode = getUniqueCode();
          const createdAt = item.lastLoginTime > 0 ? new Date(item.lastLoginTime * 1000) : new Date();

          const created = await this.prisma.member.create({
            data: {
              username: item.username,
              fullName: item.fullName,
              phone: item.phone,
              identityNumber: item.identityNumber,
              balance: cleanBalance,
              totalTopup: cleanTopup,
              totalUsageSeconds: cleanUsageSeconds,
              passwordHash,
              plainPassword: null,
              isActive: true,
              memberType: 'REGULAR',
              referralCode,
              createdAt,
            },
          });

          if (cleanBalance > 0) {
            await this.prisma.memberTransaction.create({
              data: {
                memberId: created.id,
                type: MemberTransactionType.ADJUSTMENT,
                amountDelta: cleanBalance,
                note: `Số dư ban đầu chuyển đổi từ GCafe (${cleanBalance.toLocaleString('vi-VN')} đ)`,
                createdBy: 'GCafe Migration',
              },
            });
          }
          createdCount++;
        }
      }

      const message = mode === 'replace'
        ? `Đã xóa toàn bộ hội viên cũ và nhập mới thành công ${createdCount.toLocaleString('vi-VN')} hội viên từ GCafe (đã lọc bỏ ${skippedPurgedCount.toLocaleString('vi-VN')} tài khoản không HĐ >6 tháng, số dư <500đ). Tổng số dư: ${totalBalanceImported.toLocaleString('vi-VN')} VNĐ.`
        : `Đã nhập thành công ${createdCount.toLocaleString('vi-VN')} hội viên mới và cộng dồn ${mergedCount.toLocaleString('vi-VN')} hội viên cũ (đã lọc bỏ ${skippedPurgedCount.toLocaleString('vi-VN')} tài khoản không HĐ >6 tháng, số dư <500đ). Tổng số dư bảo lưu: ${totalBalanceImported.toLocaleString('vi-VN')} VNĐ.`;

      return {
        success: true,
        mode,
        totalParsed: rawRows.length,
        uniqueCount: memberMap.size,
        createdCount,
        mergedCount,
        skippedPurgedCount,
        totalBalance: totalBalanceImported,
        message,
      };
    } finally {
      // Clean up workDir
      try {
        fs.rmSync(workDir, { recursive: true, force: true });
      } catch {}
    }
  }

  async purgeInactiveMembers() {
    const sixMonthsAgo = new Date(Date.now() - 180 * 24 * 60 * 60 * 1000);

    const recentEvents = await this.prisma.eventLog.findMany({
      where: { eventType: 'member.pc.presence', createdAt: { gte: sixMonthsAgo } },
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
      const hasRecentLogin = recentMemberIds.has(m.id) || (m.createdAt && m.createdAt >= sixMonthsAgo);
      const lowBalance = Number(m.balance) < 500;
      const lowTopup = Number(m.totalTopup) < 100000;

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
      message: `Đã dọn dẹp thành công ${toRemoveIds.length} hội viên không đăng nhập trong 6 tháng, số dư < 500đ và tổng nạp < 100.000đ. Hệ thống hiện còn lại ${remainingCount} hội viên.`,
    };
  }
}

