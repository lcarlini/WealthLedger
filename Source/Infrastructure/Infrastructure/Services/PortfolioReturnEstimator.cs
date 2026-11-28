using WealthLedger.Contracts.Domain;
using WealthLedger.Contracts.Domain.Enums;

namespace WealthLedger.Infrastructure.Services;

/// <summary>
/// One place for "what does this portfolio yield": used by the dashboard and the portfolio hub so both screens agree.
/// </summary>
public static class PortfolioReturnEstimator
{
    /// <summary>The CDI runs about 0.10 pp below the Selic target.</summary>
    public const decimal CdiSpreadBelowSelic = 0.10m;

    public static decimal? CdiFromSelic(decimal? selic) =>
        selic is > 0 ? Math.Max(0, selic.Value - CdiSpreadBelowSelic) : null;

    /// <summary>Gross annual % for a deterministic holding; null for variable income (mark-to-market, no fixed rate).</summary>
    public static decimal? GrossAnnualPercent(Investment inv, decimal? cdi)
    {
        if (AccountTypeRules.IsVariableIncome(inv.AccountType)) return null;
        if (inv.Currency == Currency.BRL)
            return cdi.HasValue ? cdi.Value * (inv.CdiPercentage / 100m) : null;
        return inv.AnnualRatePercent ?? 0m;
    }

    /// <summary>
    /// BRL-weighted average gross rate of the fixed-income part only. Variable income is excluded from the weight:
    /// counting it as 0% would drag the estimate down for every stock bought.
    /// </summary>
    public static decimal? FixedIncomeAnnualPercent(IEnumerable<Investment> investments, Func<Investment, decimal> toBrl, decimal? selic)
    {
        var cdi = CdiFromSelic(selic);
        decimal weighted = 0, weight = 0;
        foreach (var inv in investments)
        {
            var rate = GrossAnnualPercent(inv, cdi);
            if (rate is null) continue;
            var w = toBrl(inv);
            if (w <= 0) continue;
            weighted += rate.Value * w;
            weight += w;
        }

        return weight > 0 ? Math.Round(weighted / weight, 2) : null;
    }

    /// <summary>Fixed income compounds at its rate; variable income is projected flat (no assumed return).</summary>
    public static decimal Project(decimal fixedIncomeBrl, decimal variableIncomeBrl, decimal? annualPct, int years)
    {
        var grown = fixedIncomeBrl;
        if (fixedIncomeBrl > 0 && annualPct is > 0)
            grown = fixedIncomeBrl * (decimal)Math.Pow((double)(1 + annualPct.Value / 100m), years);
        return Math.Round(grown + variableIncomeBrl, 2);
    }

    /// <summary>
    /// Expected IR for comparing rates: fixed-term holdings use their full term; liquid ones use a one-year hold (17.5%).
    /// Foreign accounts pay a flat 15% on interest. Exempt products (LCI/LCA, some boxes) pay nothing.
    /// </summary>
    public static decimal ExpectedIrPercent(Investment inv)
    {
        if (inv.IsIncomeTaxExempt) return 0m;
        if (inv.Currency != Currency.BRL) return 15m;
        if (inv.MaturityDate.HasValue && inv.StartDate != default)
        {
            var days = (int)Math.Max(1, (inv.MaturityDate.Value.Date - inv.StartDate.Date).TotalDays);
            return BrazilianInvestmentTax.RegressiveIrRatePercent(days);
        }

        return BrazilianInvestmentTax.RegressiveIrRatePercent(365);
    }
}
