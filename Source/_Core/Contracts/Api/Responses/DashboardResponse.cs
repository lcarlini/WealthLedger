namespace WealthLedger.Contracts.Api.Responses;

public class DashboardResponse
{
    public int InstitutionCount { get; set; }
    public int InvestmentCount { get; set; }
    public int ArchivedInvestmentCount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal TotalPrincipal { get; set; }
    public decimal UnrealizedGain { get; set; }
    public decimal PlannedDebitsProjection { get; set; }
    public int ProjectionYears { get; set; }
    public decimal DebitsNextMonth { get; set; }
    public decimal FutureCardDebits { get; set; }
    public List<InvestmentsByTypeItem> InvestmentsByType { get; set; } = [];
    public int PendingTaskCount { get; set; }

    /// <summary>Weighted estimated annual return of active fixed-income holdings.</summary>
    public decimal? EstimatedAnnualReturnPercent { get; set; }
    public decimal? SelicPercent { get; set; }
    public decimal? IpcaPercent { get; set; }
    public decimal? ExcessOverCdiPercent { get; set; }
    public decimal? ExcessOverIpcaPercent { get; set; }
    public decimal ProjectedValue1Y { get; set; }
    public decimal ProjectedValue3Y { get; set; }
    public decimal ProjectedValue5Y { get; set; }
    public string PortfolioVerdict { get; set; } = string.Empty;
    public List<DashboardHoldingHighlight> TopHoldings { get; set; } = [];

    /// <summary>CDI used for comparisons (Selic target − 0.10).</summary>
    public decimal? CdiPercent { get; set; }

    /// <summary>The whole active portfolio expressed in each currency (0 when the rate is unknown).</summary>
    public decimal TotalUsd { get; set; }
    public decimal TotalEur { get; set; }
    public decimal UsdBrl { get; set; }
    public decimal EurBrl { get; set; }
    /// <summary>Foreign holdings exist but no rate is known, so they are left out of the BRL totals.</summary>
    public bool FxUnavailable { get; set; }
    /// <summary>Rates come from the cache or the saved file instead of a fresh Central Bank fetch.</summary>
    public bool FxFromCache { get; set; }
    public DateTime? FxQuoteDate { get; set; }

    public List<CurrencyBucket> ByCurrency { get; set; } = [];
    public decimal FixedIncomeAmount { get; set; }
    public decimal VariableIncomeAmount { get; set; }
    public LiquiditySummary Liquidity { get; set; } = new();
    /// <summary>Every active holding with its gross and after-IR rate, best net rate first.</summary>
    public List<HoldingRate> Rates { get; set; } = [];
    public DateTime GeneratedAt { get; set; }
}

public class CurrencyBucket
{
    public string Currency { get; set; } = string.Empty;
    public decimal NativeAmount { get; set; }
    public decimal AmountBrl { get; set; }
    public decimal SharePercent { get; set; }
    public int Count { get; set; }
    /// <summary>BRL per unit of this currency (1 for BRL).</summary>
    public decimal Rate { get; set; }
}

public class LiquiditySummary
{
    /// <summary>Accounts and boxes that can be withdrawn the same day.</summary>
    public decimal ImmediateBrl { get; set; }
    /// <summary>Variable income: sellable any business day, value depends on the market.</summary>
    public decimal MarketBrl { get; set; }
    /// <summary>Fixed-term money, grouped by the month it matures.</summary>
    public List<LiquidityBucket> Locked { get; set; } = [];
}

public class LiquidityBucket
{
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal AmountBrl { get; set; }
    public List<string> Names { get; set; } = [];
}

public class HoldingRate
{
    public Guid InvestmentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Institution { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public decimal AmountBrl { get; set; }
    public decimal? CdiPercentage { get; set; }
    public decimal? GrossAnnualPercent { get; set; }
    public decimal IrPercent { get; set; }
    public decimal? NetAnnualPercent { get; set; }
    /// <summary>Net rate as a % of the CDI net of 17.5% IR, so exempt and taxed products compare directly.</summary>
    public decimal? NetVsCdiPercent { get; set; }
    public bool IsIncomeTaxExempt { get; set; }
    public DateTime? MaturityDate { get; set; }
    /// <summary>"D+0", "maturity" or "market".</summary>
    public string Liquidity { get; set; } = string.Empty;
    public int DaysSinceUpdate { get; set; }
}

public class DashboardHoldingHighlight
{
    public Guid InvestmentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal AmountBrl { get; set; }
    public decimal GainPercent { get; set; }
    public string RateLabel { get; set; } = string.Empty;
}

public class InvestmentsByTypeItem
{
    public string AccountType { get; set; } = string.Empty;
    public int Count { get; set; }
    public decimal TotalAmount { get; set; }
}
