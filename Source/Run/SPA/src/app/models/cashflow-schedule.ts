export enum CashFlowItemType {
  Income = 1,
  Expense = 2,
  Debt = 3,
  CardInstallment = 4,
}

export enum CashFlowSource {
  Manual = 1,
  FromCardImport = 2,
}

export const CashFlowItemTypeLabels: Record<CashFlowItemType, string> = {
  [CashFlowItemType.Income]: 'Income',
  [CashFlowItemType.Expense]: 'Expense',
  [CashFlowItemType.Debt]: 'Debt',
  [CashFlowItemType.CardInstallment]: 'Card installment',
};

export interface CashFlowScheduleItem {
  id: string;
  name: string;
  itemType: CashFlowItemType;
  amountPerMonth: number;
  startYear: number;
  startMonth: number;
  /** 0 = open-ended (repeats until ended or changed). */
  numberOfMonths: number;
  category?: string | null;
  source: CashFlowSource;
  bankTransactionId?: string;
  displayOrder: number;
  createdDate: string;
}

export interface CashFlowScheduleItemRequest {
  id?: string;
  name: string;
  itemType: CashFlowItemType;
  amountPerMonth: number;
  startYear: number;
  startMonth: number;
  numberOfMonths: number;
  category?: string | null;
  source: CashFlowSource;
  bankTransactionId?: string;
  displayOrder: number;
}

export interface SimulationMonthColumn {
  year: number;
  month: number;
  label: string;
}

export interface SimulationRow {
  id: string;
  name: string;
  itemType: string;
  category?: string | null;
  openEnded?: boolean;
  amountsByMonth: (number | null)[];
}

export interface SimulationMatrixResponse {
  startingBalance: number;
  monthColumns: SimulationMonthColumn[];
  rows: SimulationRow[];
  totalsPerMonth: number[];
  accumulatedPerMonth: number[];
}

export interface ProposedCardInstallmentResponse {
  bankTransactionId: string;
  description: string;
  amountPerMonth: number;
  startYear: number;
  startMonth: number;
  remainingInstallments: number;
  installmentNumber: number;
  installmentTotal: number;
}

export interface MonthlyPlanItem {
  id: string;
  name: string;
  category: string;
  itemType: string;
  amount: number;
  startYear: number;
  startMonth: number;
  endYear?: number | null;
  endMonth?: number | null;
  openEnded: boolean;
  monthsLeft?: number | null;
}

export interface MonthlyPlanCategory {
  category: string;
  total: number;
  sharePercent: number;
  count: number;
}

export interface MonthlyPlanMonth {
  year: number;
  month: number;
  expenses: number;
  cardInstallments: number;
  income: number;
  surplus: number;
  byCategory: Record<string, number>;
}

export interface MonthlyPlanResponse {
  year: number;
  month: number;
  items: MonthlyPlanItem[];
  categories: MonthlyPlanCategory[];
  totalExpenses: number;
  cardInstallments: number;
  incomeGross: number;
  incomeTax: number;
  incomeNet: number;
  extraIncome: number;
  otherIncome: number;
  surplus: number;
  usdBrlUsed?: number | null;
  hasIncomeProfile: boolean;
  endingSoonCount: number;
  months: MonthlyPlanMonth[];
}

/** Suggested plan categories (free text is allowed too). */
export const PLAN_CATEGORIES = ['Escola', 'Alimentação', 'Carro', 'Casa', 'Saúde', 'Lazer', 'Assinaturas', 'Outros'];
