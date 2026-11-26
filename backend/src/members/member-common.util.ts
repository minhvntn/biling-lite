import { Prisma, PcStatus, Member } from '@prisma/client';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';

export const ACTIVE_PRESENCE_EVENT_TYPES = [
  'member.pc.presence',
  'guest.pc.presence',
  'admin.pc.presence',
] as const;

export function roundMoney(value: number): number {
  if (!Number.isFinite(value) || value <= 0) {
    return 0;
  }
  return Math.round(value);
}

export function roundMoneyAllowNegative(value: number): number {
  if (!Number.isFinite(value)) {
    return 0;
  }
  return Math.round(value);
}

export function roundMoneyZeroAllowed(value: number): number {
  if (!Number.isFinite(value) || value < 0) {
    return 0;
  }
  return Math.round(value);
}

export function roundMoneyAllowZero(value: number): number {
  if (!Number.isFinite(value) || value < 0) {
    return 0;
  }
  return Math.round(value);
}

export function getDefaultRatePerHour(): number {
  const parsed = Number(process.env.DEFAULT_HOURLY_RATE || 10000);
  if (!Number.isFinite(parsed) || parsed <= 0) {
    return 10000;
  }
  return Math.round(parsed);
}

export function toMemberItem(member: Member, rankName?: string, availablePoints?: number) {
  let effectivePlaySeconds = member.playSeconds;
  if (member.memberType === 'COMBO' && !member.isLimitedCombo) {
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
    comboExpiresAt: member.comboExpiresAt ? (member.comboExpiresAt instanceof Date ? member.comboExpiresAt.toISOString() : String(member.comboExpiresAt)) : null,
    createdAt: member.createdAt instanceof Date ? member.createdAt.toISOString() : String(member.createdAt),
    updatedAt: member.updatedAt instanceof Date ? member.updatedAt.toISOString() : String(member.updatedAt),
  };
}

export type MemberItem = ReturnType<typeof toMemberItem>;

export function calculateRankName(
  totalTopup: number,
  configs: { rankName: string; minTopup: Prisma.Decimal }[],
): string {
  if (configs.length === 0) return 'Sắt 1';
  const sorted = [...configs].sort((a, b) => Number(b.minTopup) - Number(a.minTopup));
  const matched = sorted.find((c) => totalTopup >= Number(c.minTopup));
  return matched?.rankName || 'Sắt 1';
}

export function extractActiveMemberId(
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

export async function findMemberActivePc(
  prisma: PrismaService,
  memberId: string,
  excludePcId?: string,
): Promise<{ pcId: string; pcName: string; agentId: string } | null> {
  const activePcs = await prisma.pc.findMany({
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

    const activeMemberId = extractActiveMemberId(latestPresence.payload);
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

export async function emitMemberAccountChanged(
  prisma: PrismaService,
  realtime: RealtimeService,
  member: MemberItem,
  reason: string,
  changedBy: string,
): Promise<void> {
  const activePc = await findMemberActivePc(prisma, member.id);
  if (!activePc) {
    return;
  }

  realtime.emitToAgent(activePc.agentId, 'member.account.changed', {
    memberId: member.id,
    reason,
    changedBy,
    at: new Date().toISOString(),
    member: {
      id: member.id,
      username: member.username,
      balance: member.balance,
      promoBalance: (member as any).promoBalance ?? 0,
      playSeconds: member.playSeconds,
      rank: member.rank,
      memberType: member.memberType,
      usePromoPlayTime: member.usePromoPlayTime,
      avatarId: member.avatarId ?? null,
      comboExpiresAt: member.comboExpiresAt ?? null,
      isActive: member.isActive,
    },
  });

  realtime.emitToAll('pc.status.changed', {
    pcId: activePc.pcId,
    agentId: activePc.agentId,
    previousStatus: PcStatus.IN_USE,
    status: PcStatus.IN_USE,
    at: new Date().toISOString(),
    sourceEvent: reason,
  });
}

export async function getEffectiveHourlyRate(prisma: PrismaService, baseRate: number): Promise<number> {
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

    const promotions = await prisma.timeBasedPromotion.findMany({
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


export const LOYALTY_POINT_SCALE = 1000;
export const LOYALTY_MAX_POINTS = 999999;
export const LOYALTY_DEFAULT_ENABLED = true;
export const LOYALTY_CONFIG_KEY = '__LOYALTY_PROGRAM_CONFIG__';
export const LOYALTY_USAGE_NOTE_PREFIX = 'TIEN_GIO';
export const LOYALTY_USAGE_CREATED_BY = 'HE_THONG_TIEN_GIO';
export const LOYALTY_REDEEM_NOTE_PREFIX = 'DOI_DIEM_THUONG';
export const LOYALTY_REDEEM_CREATED_BY = 'HE_THONG_DOI_DIEM';
export const LOYALTY_MIN_REDEEM_POINTS = 1;
export const LOYALTY_DEFAULT_MINUTES_PER_POINT = 10;
export const SPIN_MIN_POINTS = 1;
export const SPIN_NOTE_PREFIX = 'VONG_QUAY_MAY_MAN';
export const HORSE_RACE_PRIZE_POOL = 100;
export const HORSE_RACE_MIN_BET = 1;
export const HORSE_RACE_MAX_BET = 50;
export const HORSE_RACE_NOTE_PREFIX = 'DUA_NGUA';
export const PET_LOYALTY_MIN_FEED_COST = 2;
export const PET_LOYALTY_MIN_REVIVE_COST = 5;
export const PET_LOYALTY_MIN_PLAY_POINTS = 1;
export const PET_LOYALTY_NOTE_PREFIX = 'THU_CUNG';
