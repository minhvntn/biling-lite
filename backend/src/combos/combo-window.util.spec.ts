import { isWithinComboTimeWindow } from './combo-window.util';

describe('isWithinComboTimeWindow', () => {
  const at = (h: number, m: number) => {
    const d = new Date(2026, 10, 12, h, m, 0, 0);
    return d;
  };

  it('handles overnight window 22:00 - 06:00', () => {
    expect(isWithinComboTimeWindow('22:00', '06:00', at(15, 39))).toBe(false);
    expect(isWithinComboTimeWindow('22:00', '06:00', at(21, 59))).toBe(false);
    expect(isWithinComboTimeWindow('22:00', '06:00', at(22, 0))).toBe(true);
    expect(isWithinComboTimeWindow('22:00', '06:00', at(23, 59))).toBe(true);
    expect(isWithinComboTimeWindow('22:00', '06:00', at(0, 0))).toBe(true);
    expect(isWithinComboTimeWindow('22:00', '06:00', at(5, 59))).toBe(true);
    expect(isWithinComboTimeWindow('22:00', '06:00', at(6, 0))).toBe(false);
  });

  it('handles same-day window 08:00 - 18:00', () => {
    expect(isWithinComboTimeWindow('08:00', '18:00', at(7, 59))).toBe(false);
    expect(isWithinComboTimeWindow('08:00', '18:00', at(8, 0))).toBe(true);
    expect(isWithinComboTimeWindow('08:00', '18:00', at(17, 59))).toBe(true);
    expect(isWithinComboTimeWindow('08:00', '18:00', at(18, 0))).toBe(false);
  });

  it('treats equal bounds as 24/24 allowed', () => {
    expect(isWithinComboTimeWindow('00:00', '00:00', at(15, 39))).toBe(true);
  });
});

