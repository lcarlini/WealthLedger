/**
 * "Nesse ritmo" math: a balance that earns a yearly rate (compounded monthly, effective rate)
 * and receives a fixed contribution at the end of every month.
 */

/** Effective monthly rate for an annual percentage (13% a.a. → ~1.0237% a.m.). */
export function monthlyRate(annualPercent: number): number {
  if (!Number.isFinite(annualPercent) || annualPercent <= -100) return 0;
  return Math.pow(1 + annualPercent / 100, 1 / 12) - 1;
}

/** Balance after `months` months. */
export function futureValue(present: number, monthly: number, annualPercent: number, months: number): number {
  const r = monthlyRate(annualPercent);
  const n = Math.max(0, Math.floor(months));
  if (r === 0) return present + monthly * n;
  const growth = Math.pow(1 + r, n);
  return present * growth + monthly * ((growth - 1) / r);
}

/** Balance at the end of each month; index 0 is today. */
export function projectSeries(present: number, monthly: number, annualPercent: number, months: number): number[] {
  const r = monthlyRate(annualPercent);
  const out = [present];
  let bal = present;
  for (let i = 0; i < Math.max(0, Math.floor(months)); i++) {
    bal = bal * (1 + r) + monthly;
    out.push(bal);
  }
  return out;
}

/**
 * Months until the balance reaches `target`. 0 when already there; null when it never gets there
 * (no growth and no contribution, or more than `maxMonths`).
 */
export function monthsToTarget(
  present: number,
  monthly: number,
  annualPercent: number,
  target: number,
  maxMonths = 1200,
): number | null {
  if (present >= target) return 0;
  const r = monthlyRate(annualPercent);
  if (monthly <= 0 && (r <= 0 || present <= 0)) return null;
  let bal = present;
  for (let m = 1; m <= maxMonths; m++) {
    bal = bal * (1 + r) + monthly;
    if (bal >= target) return m;
  }
  return null;
}

/** Monthly contribution needed to reach `target` in `months` months (0 when growth alone is enough). */
export function requiredMonthly(present: number, target: number, annualPercent: number, months: number): number {
  const n = Math.max(1, Math.floor(months));
  const r = monthlyRate(annualPercent);
  if (r === 0) return Math.max(0, (target - present) / n);
  const growth = Math.pow(1 + r, n);
  const needed = ((target - present * growth) * r) / (growth - 1);
  return Math.max(0, needed);
}

/** Whole months between today and a 'yyyy-mm' (or 'yyyy-mm-dd') date; at least 1. */
export function monthsUntil(dateIso: string, today = new Date()): number {
  const [y, m] = dateIso.split('-').map(Number);
  if (!y || !m) return 1;
  return Math.max(1, (y - today.getFullYear()) * 12 + (m - 1 - today.getMonth()));
}

/** Date `months` months after today (first of month). */
export function addMonths(months: number, today = new Date()): Date {
  return new Date(today.getFullYear(), today.getMonth() + months, 1);
}

/** Next "round" milestone above the current balance: 10k steps below 100k, 50k below 500k, then 100k. */
export function nextMilestone(current: number): number {
  const step = current < 100_000 ? 10_000 : current < 500_000 ? 50_000 : 100_000;
  return Math.floor(current / step) * step + step;
}
