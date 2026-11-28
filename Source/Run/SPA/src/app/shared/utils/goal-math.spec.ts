import {
  addMonths,
  futureValue,
  monthlyRate,
  monthsToTarget,
  monthsUntil,
  nextMilestone,
  projectSeries,
  requiredMonthly,
} from './goal-math';

describe('goal-math', () => {
  it('uses the effective monthly rate', () => {
    expect(Math.pow(1 + monthlyRate(12), 12)).toBeCloseTo(1.12, 10);
    expect(monthlyRate(0)).toBe(0);
  });

  it('future value without interest is just the sum of contributions', () => {
    expect(futureValue(1000, 500, 0, 12)).toBe(7000);
  });

  it('future value with interest grows a lump sum by the annual rate in 12 months', () => {
    expect(futureValue(100_000, 0, 10, 12)).toBeCloseTo(110_000, 6);
  });

  it('series ends at the future value', () => {
    const s = projectSeries(50_000, 3_000, 14, 24);
    expect(s.length).toBe(25);
    expect(s[0]).toBe(50_000);
    expect(s[24]).toBeCloseTo(futureValue(50_000, 3_000, 14, 24), 6);
  });

  it('months to target is 0 when already there and null when unreachable', () => {
    expect(monthsToTarget(200, 0, 10, 100)).toBe(0);
    expect(monthsToTarget(100, 0, 0, 200)).toBeNull();
    expect(monthsToTarget(0, -10, 10, 200)).toBeNull();
  });

  it('months to target matches the future value it implies', () => {
    const n = monthsToTarget(104_000, 4_000, 14, 200_000)!;
    expect(n).toBeGreaterThan(0);
    expect(futureValue(104_000, 4_000, 14, n)).toBeGreaterThanOrEqual(200_000);
    expect(futureValue(104_000, 4_000, 14, n - 1)).toBeLessThan(200_000);
  });

  it('required monthly reaches the target exactly', () => {
    const pmt = requiredMonthly(104_000, 200_000, 14, 24);
    expect(futureValue(104_000, pmt, 14, 24)).toBeCloseTo(200_000, 4);
    expect(requiredMonthly(1_000_000, 100, 10, 12)).toBe(0);
    expect(requiredMonthly(0, 1200, 0, 12)).toBe(100);
  });

  it('counts months to a yyyy-mm date and adds months', () => {
    const today = new Date(2026, 10, 28); // Nov 2026
    expect(monthsUntil('2027-11', today)).toBe(12);
    expect(monthsUntil('2026-11', today)).toBe(1);
    expect(addMonths(3, today).getMonth()).toBe(1); // Feb
  });

  it('picks the next round milestone', () => {
    expect(nextMilestone(104_243)).toBe(150_000);
    expect(nextMilestone(42_000)).toBe(50_000);
    expect(nextMilestone(612_000)).toBe(700_000);
  });
});
