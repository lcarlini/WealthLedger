export interface DashboardResponse {
  institutionCount: number;
  investmentCount: number;
  archivedInvestmentCount: number;
  totalAmount: number;
  totalPrincipal: number;
  unrealizedGain: number;
  plannedDebitsProjection: number;
  projectionYears: number;
  debitsNextMonth: number;
  futureCardDebits: number;
  investmentsByType: InvestmentsByTypeItem[];
  pendingTaskCount: number;
  estimatedAnnualReturnPercent?: number;
  selicPercent?: number;
  ipcaPercent?: number;
  excessOverCdiPercent?: number;
  excessOverIpcaPercent?: number;
  projectedValue1Y: number;
  projectedValue3Y: number;
  projectedValue5Y: number;
  portfolioVerdict: string;
  topHoldings: DashboardHoldingHighlight[];
  cdiPercent?: number;
  totalUsd: number;
  totalEur: number;
  usdBrl: number;
  eurBrl: number;
  /** Foreign holdings exist but no exchange rate is known: they are missing from BRL totals. */
  fxUnavailable: boolean;
  fxFromCache: boolean;
  fxQuoteDate?: string;
  byCurrency: CurrencyBucket[];
  fixedIncomeAmount: number;
  variableIncomeAmount: number;
  liquidity: LiquiditySummary;
  rates: HoldingRate[];
  generatedAt: string;
}

export type CurrencyCode = 'BRL' | 'USD' | 'EUR';

export interface CurrencyBucket {
  currency: CurrencyCode;
  nativeAmount: number;
  amountBrl: number;
  sharePercent: number;
  count: number;
  rate: number;
}

export interface LiquiditySummary {
  immediateBrl: number;
  marketBrl: number;
  locked: { year: number; month: number; amountBrl: number; names: string[] }[];
}

export interface HoldingRate {
  investmentId: string;
  name: string;
  institution: string;
  currency: CurrencyCode;
  accountType: string;
  amount: number;
  amountBrl: number;
  cdiPercentage?: number;
  grossAnnualPercent?: number;
  irPercent: number;
  netAnnualPercent?: number;
  netVsCdiPercent?: number;
  isIncomeTaxExempt: boolean;
  maturityDate?: string;
  liquidity: 'D+0' | 'maturity' | 'market';
  daysSinceUpdate: number;
}

/** Holdings not updated for this many days get a "check the balance" badge. */
export const STALE_AFTER_DAYS = 30;

export interface DashboardHoldingHighlight {
  investmentId: string;
  name: string;
  amountBrl: number;
  gainPercent: number;
  rateLabel: string;
}

export interface InvestmentsByTypeItem {
  accountType: string;
  count: number;
  totalAmount: number;
}
