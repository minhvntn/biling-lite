import { BadRequestException } from '@nestjs/common';
import { PrismaService } from '../prisma/prisma.service';

export function parseTimeToMinutes(timeStr?: string | null): number | null {
  if (!timeStr) return null;
  const parts = timeStr.trim().split(':');
  if (parts.length !== 2) return null;
  const hours = Number(parts[0]);
  const minutes = Number(parts[1]);
  if (
    !Number.isInteger(hours) ||
    !Number.isInteger(minutes) ||
    hours < 0 ||
    hours > 23 ||
    minutes < 0 ||
    minutes > 59
  ) {
    return null;
  }
  return hours * 60 + minutes;
}

/**
 * Checks whether `now` falls inside the configured `[startTime, endTime)` daily window.
 * Supports overnight windows (e.g. `22:00` - `06:00`) and treats equal/invalid bounds as 24/24.
 */
export function isWithinComboTimeWindow(
  startTime?: string | null,
  endTime?: string | null,
  now: Date = new Date(),
): boolean {
  const startMin = parseTimeToMinutes(startTime);
  const endMin = parseTimeToMinutes(endTime);
  if (startMin === null || endMin === null || startMin === endMin) {
    return true;
  }

  const nowMin = now.getHours() * 60 + now.getMinutes();
  if (startMin < endMin) {
    return nowMin >= startMin && nowMin < endMin;
  }

  // Overnight range, e.g. 22:00 (1320) -> 06:00 (360)
  return nowMin >= startMin || nowMin < endMin;
}

export async function findComboPackageForMember(
  prisma: PrismaService,
  fullName?: string | null,
): Promise<{ name: string; startTime: string; endTime: string } | null> {
  if (!fullName) return null;
  const normalized = fullName.trim().replace(/^combo\s+/i, '').trim().toLowerCase();
  if (!normalized) return null;

  const packages = await prisma.comboPackage.findMany({
    select: { name: true, startTime: true, endTime: true },
  });
  return packages.find((pkg) => pkg.name.trim().toLowerCase() === normalized) ?? null;
}

export async function assertComboWindowAllowed(
  prisma: PrismaService,
  member: { memberType?: string | null; fullName?: string | null },
  now: Date = new Date(),
): Promise<void> {
  if (member.memberType !== 'COMBO') return;
  const pkg = await findComboPackageForMember(prisma, member.fullName);
  if (!pkg) return;

  if (!isWithinComboTimeWindow(pkg.startTime, pkg.endTime, now)) {
    throw new BadRequestException(
      `Tài khoản Combo chỉ được phép chơi trong khung giờ ${pkg.startTime} - ${pkg.endTime}.`,
    );
  }
}

