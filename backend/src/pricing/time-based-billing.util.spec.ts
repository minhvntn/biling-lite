import {
  calculateSessionAmountByPromotions,
  getEffectiveHourlyRateAt,
  getActivePromotionsAt,
  TimeBasedPromotionLite,
} from './time-based-billing.util';

describe('TimeBasedBillingUtil - FIN-01 Financial Test Suite', () => {
  const at = (year: number, month: number, day: number, hour: number, minute: number, second = 0) =>
    new Date(year, month - 1, day, hour, minute, second);

  describe('getEffectiveHourlyRateAt', () => {
    it('returns base rate when no promotions exist', () => {
      const rate = getEffectiveHourlyRateAt(12000, at(2026, 11, 23, 10, 0), []);
      expect(rate).toBe(12000);
    });

    it('returns base rate when promotions are inactive', () => {
      const promos: TimeBasedPromotionLite[] = [
        {
          name: 'Golden Hour (Disabled)',
          daysOfWeek: [1], // Monday
          startTime: '08:00',
          endTime: '12:00',
          discountPercent: 50,
          isActive: false,
        },
      ];
      // Monday 10:00
      const rate = getEffectiveHourlyRateAt(10000, at(2026, 11, 23, 10, 0), promos);
      expect(rate).toBe(10000);
    });

    it('applies discount for matching same-day window', () => {
      const promos: TimeBasedPromotionLite[] = [
        {
          name: 'Morning Happy Hour',
          daysOfWeek: [1, 2, 3, 4, 5],
          startTime: '08:00',
          endTime: '12:00',
          discountPercent: 20,
          isActive: true,
        },
      ];
      // Monday 09:30
      const rate = getEffectiveHourlyRateAt(10000, at(2026, 11, 23, 9, 30), promos);
      expect(rate).toBe(8000); // 10000 * (1 - 0.2)
    });

    it('selects best discount when multiple promotions match', () => {
      const promos: TimeBasedPromotionLite[] = [
        {
          name: 'Promo A (10%)',
          daysOfWeek: [1],
          startTime: '08:00',
          endTime: '18:00',
          discountPercent: 10,
          isActive: true,
        },
        {
          name: 'Promo B (40%)',
          daysOfWeek: [1],
          startTime: '10:00',
          endTime: '14:00',
          discountPercent: 40,
          isActive: true,
        },
        {
          name: 'Promo C (25%)',
          daysOfWeek: [1],
          startTime: '09:00',
          endTime: '12:00',
          discountPercent: 25,
          isActive: true,
        },
      ];
      // Monday 11:00 -> Promo B matches (40% discount)
      const rate = getEffectiveHourlyRateAt(10000, at(2026, 11, 23, 11, 0), promos);
      expect(rate).toBe(6000);
    });

    it('handles overnight promo window (22:00 -> 06:00)', () => {
      const nightPromo: TimeBasedPromotionLite = {
        name: 'Night Owl 30%',
        daysOfWeek: [1, 2, 3, 4, 5, 6, 0],
        startTime: '22:00',
        endTime: '06:00',
        discountPercent: 30,
        isActive: true,
      };

      // 21:59 -> outside night window
      expect(getEffectiveHourlyRateAt(10000, at(2026, 11, 23, 21, 59), [nightPromo])).toBe(10000);
      // 22:00 -> start of night window
      expect(getEffectiveHourlyRateAt(10000, at(2026, 11, 23, 22, 0), [nightPromo])).toBe(7000);
      // 03:00 -> middle of night window
      expect(getEffectiveHourlyRateAt(10000, at(2026, 11, 24, 3, 0), [nightPromo])).toBe(7000);
      // 05:59 -> end boundary
      expect(getEffectiveHourlyRateAt(10000, at(2026, 11, 24, 5, 59), [nightPromo])).toBe(7000);
      // 06:00 -> outside
      expect(getEffectiveHourlyRateAt(10000, at(2026, 11, 24, 6, 0), [nightPromo])).toBe(10000);
    });

    it('matches annualDates like 01/01 regardless of day of week', () => {
      const newYearPromo: TimeBasedPromotionLite = {
        name: 'New Year Special 50%',
        daysOfWeek: [],
        annualDates: ['01/01'],
        startTime: '00:00',
        endTime: '23:59',
        discountPercent: 50,
        isActive: true,
      };

      // 2026-01-01 at 12:00
      expect(getEffectiveHourlyRateAt(10000, at(2026, 1, 1, 12, 0), [newYearPromo])).toBe(5000);
      // 2026-01-02 at 12:00 -> not match
      expect(getEffectiveHourlyRateAt(10000, at(2026, 1, 2, 12, 0), [newYearPromo])).toBe(10000);
    });
  });

  describe('calculateSessionAmountByPromotions', () => {
    const baseHourlyRate = 12000; // 200 VND/minute

    it('returns 0 if endedAt is earlier than startedAt', () => {
      const amount = calculateSessionAmountByPromotions({
        startedAt: at(2026, 11, 23, 10, 30),
        endedAt: at(2026, 11, 23, 10, 0),
        baseHourlyRate,
        promotions: [],
        mode: 'PER_SECOND',
      });
      expect(amount).toBe(0);
    });

    describe('Mode: PER_MINUTE_STARTED', () => {
      it('charges exactly 1 minute if start equals end', () => {
        const time = at(2026, 11, 23, 10, 0);
        const amount = calculateSessionAmountByPromotions({
          startedAt: time,
          endedAt: time,
          baseHourlyRate,
          promotions: [],
          mode: 'PER_MINUTE_STARTED',
        });
        expect(amount).toBe(200); // 12000 / 60
      });

      it('charges exactly 30 minutes for 30 minutes played without promos', () => {
        const amount = calculateSessionAmountByPromotions({
          startedAt: at(2026, 11, 23, 10, 0),
          endedAt: at(2026, 11, 23, 10, 30),
          baseHourlyRate,
          promotions: [],
          mode: 'PER_MINUTE_STARTED',
        });
        expect(amount).toBe(6000); // 30 mins * 200 VND
      });

      it('correctly calculates amount crossing promotional boundary', () => {
        // Night discount 50% starts at 22:00 (100 VND/min instead of 200 VND/min)
        const promo: TimeBasedPromotionLite = {
          name: 'Night 50%',
          daysOfWeek: [1],
          startTime: '22:00',
          endTime: '23:59',
          discountPercent: 50,
          isActive: true,
        };

        // Played from 21:50 to 22:20 (10 mins normal + 20 mins promo)
        const amount = calculateSessionAmountByPromotions({
          startedAt: at(2026, 11, 23, 21, 50),
          endedAt: at(2026, 11, 23, 22, 20),
          baseHourlyRate,
          promotions: [promo],
          mode: 'PER_MINUTE_STARTED',
        });

        // 10 mins * 200 VND = 2000 VND
        // 20 mins * 100 VND = 2000 VND
        // Total expected = 4000 VND
        expect(amount).toBe(4000);
      });
    });

    describe('Mode: PER_SECOND', () => {
      it('returns 0 for 0 seconds duration', () => {
        const time = at(2026, 11, 23, 10, 0);
        const amount = calculateSessionAmountByPromotions({
          startedAt: time,
          endedAt: time,
          baseHourlyRate,
          promotions: [],
          mode: 'PER_SECOND',
        });
        expect(amount).toBe(0);
      });

      it('charges accurately per second for 1800 seconds (30 minutes)', () => {
        const amount = calculateSessionAmountByPromotions({
          startedAt: at(2026, 11, 23, 10, 0, 0),
          endedAt: at(2026, 11, 23, 10, 30, 0),
          baseHourlyRate: 12000,
          promotions: [],
          mode: 'PER_SECOND',
        });
        expect(amount).toBeCloseTo(6000, 2);
      });

      it('charges sub-minute seconds proportionally', () => {
        // 45 seconds at 12000 VND/hr -> 12000 * (45 / 3600) = 150 VND
        const amount = calculateSessionAmountByPromotions({
          startedAt: at(2026, 11, 23, 10, 0, 0),
          endedAt: at(2026, 11, 23, 10, 0, 45),
          baseHourlyRate: 12000,
          promotions: [],
          mode: 'PER_SECOND',
        });
        expect(amount).toBeCloseTo(150, 2);
      });

      it('accurately splits seconds across minute boundaries with discount shift', () => {
        const promo: TimeBasedPromotionLite = {
          name: 'Happy Hour 50%',
          daysOfWeek: [1],
          startTime: '10:00',
          endTime: '11:00',
          discountPercent: 50,
          isActive: true,
        };

        // 09:59:30 to 10:00:30 (30s normal @ 12000/hr + 30s promo @ 6000/hr)
        const amount = calculateSessionAmountByPromotions({
          startedAt: at(2026, 11, 23, 9, 59, 30),
          endedAt: at(2026, 11, 23, 10, 0, 30),
          baseHourlyRate: 12000,
          promotions: [promo],
          mode: 'PER_SECOND',
        });

        // 30s normal = 30 * (12000/3600) = 100 VND
        // 30s promo  = 30 * (6000/3600)  = 50 VND
        // Total = 150 VND
        expect(amount).toBeCloseTo(150, 2);
      });
    });
  });
});
