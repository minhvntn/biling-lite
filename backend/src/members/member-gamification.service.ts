import { Injectable, BadRequestException, NotFoundException, ConflictException, Optional } from '@nestjs/common';
import { Prisma, Member, MemberTransaction, MemberTransactionType, EventLog, EventSource } from '@prisma/client';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';
import { PcsService } from '../pcs/pcs.service';
import { assertComboWindowAllowed } from '../combos/combo-window.util';
import { UpdateLoyaltySettingsDto } from './dto/update-loyalty-settings.dto';
import { RecordMemberUsageDto } from './dto/record-member-usage.dto';
import { RedeemLoyaltyPointsDto } from './dto/redeem-loyalty-points.dto';
import { RedeemPromoTimeDto } from './dto/redeem-promo-time.dto';
import { UpdateLoyaltyRankDto } from './dto/update-loyalty-rank.dto';
import { UpdateSpinPrizeSettingsDto } from './dto/update-spin-prize-settings.dto';
import { UpdateHorseRaceSettingsDto } from './dto/update-horse-race-settings.dto';
import { PetLoyaltyPointsDto } from './dto/pet-loyalty-points.dto';
import { LoyaltyDailyCheckinDto } from './dto/loyalty-daily-checkin.dto';
import { HorseRaceDto } from './dto/horse-race.dto';
import { UpdateLuckyEnvelopeSettingsDto } from './dto/lucky-envelope-settings.dto';
import { OpenLuckyEnvelopeDto } from './dto/open-lucky-envelope.dto';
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
  MemberItem,
} from './member-common.util';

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
export const LOYALTY_USAGE_CREATED_BY = 'client.session.loyalty';
export const LOYALTY_REDEEM_CREATED_BY = 'client.loyalty';
export const LOYALTY_REDEEM_NOTE_PREFIX = 'LOYALTY_REDEEM';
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
  amount: number;
  chance: number;
  label: string;
};

const DEFAULT_SPIN_PRIZE_TABLE: ReadonlyArray<SpinPrizeItem> = [
  { amount: 0, chance: 28, label: '0đ' },
  { amount: 500, chance: 18, label: '500đ' },
  { amount: 1000, chance: 15, label: '1k' },
  { amount: 2000, chance: 12, label: '2k' },
  { amount: 3000, chance: 10, label: '3k' },
  { amount: 4000, chance: 7, label: '4k' },
  { amount: 5000, chance: 5, label: '5k' },
  { amount: 8000, chance: 3, label: '8k' },
  { amount: 10000, chance: 1.5, label: '10k' },
  { amount: 20000, chance: 0.5, label: '20k' },
];

function formatSpinPrizeLabel(amount: number): string {
  if (amount <= 0) return '0đ';
  if (amount >= 1000 && amount % 1000 === 0) {
    return `${amount / 1000}k`;
  }
  if (amount >= 1000 && amount % 500 === 0) {
    return `${amount / 1000}k`;
  }
  return `${amount.toLocaleString('en-US')}đ`;
}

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
export class MemberGamificationService {
  private static readonly spinLockByMemberId = new Map<string, number>();

  constructor(
    private readonly prisma: PrismaService,
    private readonly realtime: RealtimeService,
    @Optional() private readonly pcsService?: PcsService,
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

  private async findMemberActivePc(
    memberId: string,
    excludePcId?: string,
  ): Promise<{ pcId: string; pcName: string; agentId: string } | null> {
    return findMemberActivePc(this.prisma, memberId, excludePcId);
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

      // Hybrid VIP Member logic:
      // 1) If VIP has prepaid balance (or enabled promo balance), deduct wallet first & advance activeSession.startedAt
      //    by the wallet-paid seconds so there is zero double-charging.
      // 2) Once wallet reaches 0, seamlessly continue in postpaid mode (never lock VIP out).
      if (member.memberType === 'VIP') {
        const vipCanUsePromo = member.usePromoPlayTime !== false;
        const vipAvailablePromo = vipCanUsePromo
          ? Math.max(0, Number((member as any).promoBalance ?? 0))
          : 0;
        const vipAvailableCash = Math.max(0, Number(member.balance));
        if (vipAvailablePromo + vipAvailableCash <= 0) {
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
        txNote: string,
        promoBalanceDelta = 0,
      ) => {
        if (!txNote.includes('PERIODIC')) {
          await tx.memberTransaction.create({
            data: {
              memberId: member.id,
              type: MemberTransactionType.ADJUSTMENT,
              amountDelta,
              promoBalanceDelta,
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
              promoBalanceDelta: { increment: promoBalanceDelta },
              playSecondsDelta: { increment: playSecondsDelta },
            },
          });
        } else {
          await tx.memberTransaction.create({
            data: {
              memberId: member.id,
              type: MemberTransactionType.ADJUSTMENT,
              amountDelta,
              promoBalanceDelta,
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

        const pricePerSecond = pricePerMinute / 60;
        const canUsePromoBalance = member.usePromoPlayTime !== false;
        const currentPromoBalance = canUsePromoBalance
          ? Math.max(0, Number((member as any).promoBalance ?? 0))
          : 0;
        const currentBalance = Math.max(0, Number(member.balance));
        const totalAvailable = currentPromoBalance + currentBalance;

        let costAmount = 0;
        if (pricePerSecond > 0 && totalAvailable > 0) {
          const maxSecondsForTotal = totalAvailable / pricePerSecond;
          costAmount = Number((remainingSeconds * pricePerSecond).toFixed(2));

          if (remainingSeconds >= Math.floor(maxSecondsForTotal) || (totalAvailable - costAmount) < pricePerSecond) {
            costAmount = totalAvailable;
          } else {
            costAmount = Math.min(costAmount, totalAvailable);
          }
        }

        if (costAmount > 0) {
          const promoDeduct = Math.min(currentPromoBalance, costAmount);
          const cashDeduct = Math.max(0, Number((costAmount - promoDeduct).toFixed(2)));
          let actualPromoDeducted = 0;
          let actualCashDeducted = 0;

          const updateResult = await tx.member.updateMany({
            where: {
              id: member.id,
              promoBalance: { gte: promoDeduct },
              balance: { gte: cashDeduct },
            },
            data: {
              ...(promoDeduct > 0 ? { promoBalance: { decrement: promoDeduct } } : {}),
              ...(cashDeduct > 0 ? { balance: { decrement: cashDeduct } } : {}),
            },
          });

          if (updateResult.count === 0) {
            const latestMember = await tx.member.findUnique({ where: { id: member.id } });
            const latestCanUsePromo = latestMember?.usePromoPlayTime !== false;
            const actualPromo = latestMember && latestCanUsePromo
              ? Math.max(0, Number((latestMember as any).promoBalance ?? 0))
              : 0;
            const actualBal = latestMember ? Math.max(0, Number(latestMember.balance)) : 0;
            const fallbackPromo = Math.min(actualPromo, costAmount);
            const fallbackCash = Math.min(actualBal, Math.max(0, Number((costAmount - fallbackPromo).toFixed(2))));

            if (fallbackPromo > 0 || fallbackCash > 0) {
              await tx.member.update({
                where: { id: member.id },
                data: {
                  ...(fallbackPromo > 0 ? { promoBalance: { decrement: fallbackPromo } } : {}),
                  ...(fallbackCash > 0 ? { balance: { decrement: fallbackCash } } : {}),
                },
              });
              actualPromoDeducted = fallbackPromo;
              actualCashDeducted = fallbackCash;
            }

            if (fallbackCash > 0 || fallbackPromo > 0) {
              await mergeOrCreateTx(-fallbackCash, -remainingSeconds, `${note}:CASH_CHARGE`, -fallbackPromo);
            }
          } else {
            actualPromoDeducted = promoDeduct;
            actualCashDeducted = cashDeduct;
            await mergeOrCreateTx(-cashDeduct, -remainingSeconds, `${note}:CASH_CHARGE`, -promoDeduct);
          }

          updatedMember = await tx.member.findUniqueOrThrow({ where: { id: member.id } });

          // Hybrid VIP: keep activeSession.startedAt at NOW while wallet still covers the session;
          // if wallet just ran out mid-tick, advance startedAt only by the wallet-paid seconds.
          if (member.memberType === 'VIP' && (actualPromoDeducted > 0 || actualCashDeducted > 0) && pricePerSecond > 0) {
            const totalDeducted = actualPromoDeducted + actualCashDeducted;
            const paidSeconds = Math.min(remainingSeconds, Math.max(1, Math.round(totalDeducted / pricePerSecond)));
            const remainingWalletAfter =
              Math.max(0, Number(updatedMember.balance)) +
              (updatedMember.usePromoPlayTime !== false ? Math.max(0, Number((updatedMember as any).promoBalance ?? 0)) : 0);
            const activePcId = pc?.id ?? (await this.findMemberActivePc(member.id))?.pcId;
            if (activePcId && paidSeconds > 0) {
              const vipSession = await tx.session.findFirst({
                where: { pcId: activePcId, status: 'ACTIVE' },
                orderBy: { startedAt: 'desc' },
              });
              if (vipSession) {
                const nowMs = Date.now();
                const currentLagMs = nowMs - vipSession.startedAt.getTime();
                // Chỉ snap về NOW khi không có nợ trả sau cũ (lag <= 90s); nếu đang có nợ trả sau thật thì chỉ tịnh tiến đúng paidSeconds
                const nextStartedAtMs =
                  remainingWalletAfter > 0 && currentLagMs <= 90_000
                    ? nowMs
                    : Math.min(nowMs, vipSession.startedAt.getTime() + paidSeconds * 1000);
                await tx.session.update({
                  where: { id: vipSession.id },
                  data: { startedAt: new Date(nextStartedAtMs) },
                });
              }
            }
            consumedSeconds += paidSeconds;
          }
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
    const lastSpinAt = MemberGamificationService.spinLockByMemberId.get(memberId) ?? 0;
    if (now - lastSpinAt < 2500) {
      throw new BadRequestException('Vòng quay đang quay, vui lòng chờ trong giây lát!');
    }
    MemberGamificationService.spinLockByMemberId.set(memberId, now);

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
      let wonPrize: SpinPrizeItem = prizeTable[0] ?? { amount: 0, chance: 0, label: '0đ' };

      const rand = Math.random() * 100;
      let cumulativeChance = 0;
      for (const prize of prizeTable) {
        cumulativeChance += prize.chance;
        if (rand <= cumulativeChance) {
          wonPrize = prize;
          break;
        }
      }

      const wonAmount = Math.max(0, Math.round(wonPrize.amount));

      // 3. Reward won Promo Balance (Tiền KM) directly for both Regular and VIP members
      if (wonAmount > 0) {
        const rewardNote = `LUCKY_SPIN_WIN: Trúng ${wonAmount.toLocaleString('en-US')} đ Tiền KM`;

        await tx.member.update({
          where: { id: memberId },
          data: { promoBalance: { increment: wonAmount } },
        });
        await tx.memberTransaction.create({
          data: {
            memberId,
            type: MemberTransactionType.ADJUSTMENT,
            amountDelta: 0,
            promoBalanceDelta: wonAmount,
            playSecondsDelta: 0,
            note: rewardNote,
            createdBy,
          },
        });
      }

      await tx.eventLog.create({
        data: {
          source: EventSource.CLIENT,
          eventType: 'member.loyalty.spin',
          pcId: null,
          payload: {
            memberId,
            betPoints,
            wonAmount,
            prizeLabel: wonPrize.label,
            at: new Date().toISOString(),
          },
        },
      });

      const loyalty = await this.buildLoyaltySnapshot(memberId, tx);
      const updatedMember = await tx.member.findUnique({ where: { id: memberId } });
      const rankConfigs = await tx.loyaltyRankConfig.findMany({ orderBy: { minTopup: 'desc' } });

      return {
        wonAmount,
        wonMinutes: 0,
        prizeLabel: wonPrize.label,
        costPoints: betPoints,
        spunAt: new Date().toISOString(),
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
        amount: item.amount,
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
        `Tổng tỉ lệ phải bằng 100%. Hiện tại: ${Number(totalChance.toFixed(4))}%`,
      );
    }

    const updatedBy = payload.updatedBy?.trim() || 'admin.desktop';
    const updated = await this.prisma.appSetting.upsert({
      where: { key: LOYALTY_SPIN_CONFIG_KEY },
      update: {
        value: JSON.stringify(normalized.map((item) => ({
          amount: item.amount,
          chance: item.chance,
        }))),
      },
      create: {
        key: LOYALTY_SPIN_CONFIG_KEY,
        value: JSON.stringify(normalized.map((item) => ({
          amount: item.amount,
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


    async getLoyaltySettingsItem(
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


  async buildLoyaltySnapshot(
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
      throw new BadRequestException('Cấu hình vòng quay không hợp lệ');
    }

    if (raw.length === 0) {
      throw new BadRequestException('Cấu hình vòng quay không được rỗng');
    }

    // Legacy config saved with "minutes" instead of "amount" -> auto-migrate to default Tiền KM table
    const isLegacyMinutesConfig = raw.every(
      (entry) =>
        entry &&
        typeof entry === 'object' &&
        (entry as { amount?: unknown }).amount === undefined &&
        (entry as { minutes?: unknown }).minutes !== undefined,
    );
    if (isLegacyMinutesConfig) {
      return DEFAULT_SPIN_PRIZE_TABLE.map((item) => ({ ...item }));
    }

    const incomingMap = new Map<number, number>();
    for (const entry of raw) {
      if (!entry || typeof entry !== 'object') {
        throw new BadRequestException('Cấu hình vòng quay không hợp lệ');
      }

      const amount = Number((entry as { amount?: unknown }).amount);
      const chance = Number((entry as { chance?: unknown }).chance);

      if (!Number.isFinite(amount) || !Number.isInteger(amount) || amount < 0 || amount > 1000000) {
        throw new BadRequestException('Giá trị Tiền KM không hợp lệ (chỉ cho phép 0 - 1,000,000 đ)');
      }
      if (!Number.isFinite(chance) || chance < 0 || chance > 100) {
        throw new BadRequestException('Giá trị tỉ lệ (%) không hợp lệ');
      }
      if (incomingMap.has(amount)) {
        throw new BadRequestException(`Mốc ${amount.toLocaleString('en-US')} đ bị trùng lặp`);
      }

      incomingMap.set(amount, Number(chance.toFixed(4)));
    }

    return Array.from(incomingMap.entries())
      .sort((a, b) => a[0] - b[0])
      .map(([amount, chance]) => ({
        amount,
        chance,
        label: formatSpinPrizeLabel(amount),
      }));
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


  private static readonly promoToggleCooldownMap = new Map<string, number>();

  async updatePromoPlayTimeMode(memberId: string, usePromoPlayTime: boolean) {
    const member = await this.prisma.member.findUnique({ where: { id: memberId } });
    if (!member) throw new NotFoundException('Member not found');

    if (member.usePromoPlayTime !== usePromoPlayTime) {
      const now = Date.now();
      const lastToggleAt = MemberGamificationService.promoToggleCooldownMap.get(memberId) ?? 0;
      const elapsedMs = now - lastToggleAt;
      if (elapsedMs < 30_000) {
        const waitSec = Math.max(1, Math.ceil((30_000 - elapsedMs) / 1000));
        throw new BadRequestException(
          `Bạn chỉ có thể bật/tắt Tiền khuyến mãi mỗi 30 giây 1 lần (vui lòng đợi ${waitSec} giây).`,
        );
      }
      MemberGamificationService.promoToggleCooldownMap.set(memberId, now);
    }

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
          ...(amountCredit > 0 ? { promoBalance: { increment: amountCredit } } : {}),
        },
      });

      const minutes = Math.round(redeemSeconds / 60);
      const resetMinutes = Math.round(activeSessionResetSeconds / 60);
      const defaultNote = isVip
        ? activeSessionResetSeconds > 0
          ? `Đổi ${minutes} phút KM (VIP cấn trừ ${resetMinutes} phút đã chơi)`
          : `Đổi ${minutes} phút KM (VIP cấn trừ)`
        : `Đổi ${minutes} phút KM (+${amountCredit.toLocaleString('vi-VN')} VND vào TK Khuyến mãi)`;
      const note = payload.note?.trim() || defaultNote;

      await tx.memberTransaction.create({
        data: {
          memberId: member.id,
          type: MemberTransactionType.ADJUSTMENT,
          amountDelta: 0,
          promoBalanceDelta: amountCredit,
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

}