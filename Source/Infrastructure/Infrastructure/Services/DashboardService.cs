using WealthLedger.Application.Repositories;
using WealthLedger.Application.Services;
using WealthLedger.Contracts.Api.Responses;
using WealthLedger.Contracts.Domain;
using WealthLedger.Contracts.Domain.Enums;

namespace WealthLedger.Infrastructure.Services;

public class DashboardService : IDashboardService
{
    private readonly IRepository<FinancialInstitution> _institutionRepository;
    private readonly IRepository<Investment> _investmentRepository;
    private readonly IRepository<CashFlowScheduleItem> _scheduleRepository;
    private readonly ITaskService _taskService;
    private readonly IMarketDataService _marketDataService;
    private readonly TimeProvider _time;

    /// <summary>Holdings whose amount was not touched for this long are flagged as possibly out of date.</summary>
    public const int StaleAfterDays = 30;

    public DashboardService(
        IRepository<FinancialInstitution> institutionRepository,
        IRepository<Investment> investmentRepository,
        IRepository<CashFlowScheduleItem> scheduleRepository,
        ITaskService taskService,
        IMarketDataService marketDataService,
        TimeProvider? time = null)
    {
        _institutionRepository = institutionRepository;
        _investmentRepository = investmentRepository;
        _scheduleRepository = scheduleRepository;
        _taskService = taskService;
        _marketDataService = marketDataService;
        _time = time ?? TimeProvider.System;
    }

    public async Task<DashboardResponse> GetDashboardAsync(int projectionYears = 3, bool forceMarketRefresh = false)
    {
        projectionYears = Math.Clamp(projectionYears, 1, 100);
        var projectionMonths = projectionYears * 12;
        var institutions = (await _institutionRepository.GetAllAsync()).ToList();
        var institutionNames = institutions.ToDictionary(i => i.Id, i => i.Name);
        var allInvestments = (await _investmentRepository.GetAllAsync()).ToList();
        foreach (var inv in allInvestments)
            InvestmentService.NormalizeLifecycleFields(inv);

        var investments = allInvestments.Where(i => i.Status == InvestmentStatus.Active).ToList();
        var archivedCount = allInvestments.Count(i => i.Status == InvestmentStatus.Archived);
        var pendingCount = await _taskService.GetPendingCountAsync();

        var marketData = await _marketDataService.GetMarketDataAsync(forceMarketRefresh);
        decimal usdBrl = marketData.UsdBrl > 0 ? marketData.UsdBrl : 0;
        decimal eurBrl = marketData.EurBrl > 0 ? marketData.EurBrl : 0;
        var selic = marketData.SelicPercentPerYear;
        var ipca = marketData.IpcaPercentPerYear;
        var cdi = PortfolioReturnEstimator.CdiFromSelic(selic);

        decimal RateOf(Currency c) => c switch
        {
            Currency.USD => usdBrl,
            Currency.EUR => eurBrl,
            _ => 1m
        };

        decimal ToBrl(Investment i) => i.Amount * RateOf(i.Currency);

        decimal PrincipalBrl(Investment i) => (i.PrincipalAmount > 0 ? i.PrincipalAmount : i.Amount) * RateOf(i.Currency);

        var fxUnavailable = investments.Any(i => i.Currency != Currency.BRL && RateOf(i.Currency) <= 0);

        var byType = investments
            .GroupBy(i => i.AccountType)
            .Select(g => new InvestmentsByTypeItem
            {
                AccountType = g.Key.ToString(),
                Count = g.Count(),
                TotalAmount = g.Sum(ToBrl)
            })
            .ToList();

        // ── Planned debits (Brazil local months) ──
        var scheduleItems = (await _scheduleRepository.GetAllAsync()).ToList();
        var debitTypes = new HashSet<CashFlowItemType>
        {
            CashFlowItemType.Debt,
            CashFlowItemType.Expense,
            CashFlowItemType.CardInstallment
        };

        var nextMonthDate = LocalClock.MonthStart(_time).AddMonths(1);
        var debits = scheduleItems.Where(item => debitTypes.Contains(item.ItemType)).ToList();
        var plannedDebitsProjection = debits.Sum(item =>
            ScheduleMath.SumFrom(item, nextMonthDate.Year, nextMonthDate.Month, projectionMonths));
        var debitsNextMonth = debits
            .Where(item => ScheduleMath.IsActiveInMonth(item, nextMonthDate.Year, nextMonthDate.Month))
            .Sum(item => Math.Abs(item.AmountPerMonth));
        var futureCardDebits = scheduleItems
            .Where(item => item.ItemType == CashFlowItemType.CardInstallment && !ScheduleMath.IsOpenEnded(item))
            .Sum(item => ScheduleMath.SumFrom(item, nextMonthDate.Year, nextMonthDate.Month, int.MaxValue / 2));

        // ── Totals ──
        var totalAmount = investments.Sum(ToBrl);
        var totalPrincipal = investments.Sum(PrincipalBrl);
        var unrealized = totalAmount - totalPrincipal;
        var variableBrl = investments.Where(i => AccountTypeRules.IsVariableIncome(i.AccountType)).Sum(ToBrl);
        var fixedBrl = totalAmount - variableBrl;

        var fixedRate = PortfolioReturnEstimator.FixedIncomeAnnualPercent(investments, ToBrl, selic);
        // Rate of the fixed-income part. Variable income has no assumed return and is left out of the weight,
        // so buying stocks does not make the fixed-income portfolio look worse.
        var estimatedAnnual = fixedRate;
        decimal? excessCdi = estimatedAnnual.HasValue && cdi.HasValue
            ? Math.Round(estimatedAnnual.Value - cdi.Value, 2)
            : null;
        decimal? excessIpca = estimatedAnnual.HasValue && ipca.HasValue
            ? Math.Round(estimatedAnnual.Value - ipca.Value, 2)
            : null;

        var verdict = BuildPortfolioVerdict(estimatedAnnual, cdi, ipca, excessCdi, excessIpca);

        var topHoldings = investments
            .Select(i =>
            {
                var amt = ToBrl(i);
                var prin = PrincipalBrl(i);
                var gainPct = prin > 0 ? Math.Round((amt - prin) / prin * 100m, 2) : 0m;
                return new DashboardHoldingHighlight
                {
                    InvestmentId = i.Id,
                    Name = i.Name,
                    AmountBrl = amt,
                    GainPercent = gainPct,
                    RateLabel = RateLabel(i)
                };
            })
            .OrderByDescending(h => Math.Abs(h.GainPercent))
            .Take(5)
            .ToList();

        // ── Per currency ──
        var byCurrency = investments
            .GroupBy(i => i.Currency)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var brl = g.Sum(ToBrl);
                return new CurrencyBucket
                {
                    Currency = g.Key.ToString(),
                    NativeAmount = g.Sum(i => i.Amount),
                    AmountBrl = brl,
                    SharePercent = totalAmount > 0 ? Math.Round(brl / totalAmount * 100m, 1) : 0,
                    Count = g.Count(),
                    Rate = RateOf(g.Key)
                };
            })
            .ToList();

        var today = LocalClock.Today(_time);

        return new DashboardResponse
        {
            InstitutionCount = institutions.Count,
            InvestmentCount = investments.Count,
            ArchivedInvestmentCount = archivedCount,
            TotalAmount = totalAmount,
            TotalPrincipal = totalPrincipal,
            UnrealizedGain = unrealized,
            PlannedDebitsProjection = plannedDebitsProjection,
            ProjectionYears = projectionYears,
            DebitsNextMonth = debitsNextMonth,
            FutureCardDebits = futureCardDebits,
            InvestmentsByType = byType,
            PendingTaskCount = pendingCount,
            EstimatedAnnualReturnPercent = estimatedAnnual,
            SelicPercent = selic,
            CdiPercent = cdi,
            IpcaPercent = ipca,
            ExcessOverCdiPercent = excessCdi,
            ExcessOverIpcaPercent = excessIpca,
            ProjectedValue1Y = PortfolioReturnEstimator.Project(fixedBrl, variableBrl, fixedRate, 1),
            ProjectedValue3Y = PortfolioReturnEstimator.Project(fixedBrl, variableBrl, fixedRate, 3),
            ProjectedValue5Y = PortfolioReturnEstimator.Project(fixedBrl, variableBrl, fixedRate, 5),
            PortfolioVerdict = verdict,
            TopHoldings = topHoldings,
            UsdBrl = usdBrl,
            EurBrl = eurBrl,
            TotalUsd = usdBrl > 0 ? Math.Round(totalAmount / usdBrl, 2) : 0,
            TotalEur = eurBrl > 0 ? Math.Round(totalAmount / eurBrl, 2) : 0,
            FxUnavailable = fxUnavailable,
            FxFromCache = marketData.FxFromCache,
            FxQuoteDate = marketData.LastUpdatedFx,
            ByCurrency = byCurrency,
            FixedIncomeAmount = fixedBrl,
            VariableIncomeAmount = variableBrl,
            Liquidity = BuildLiquidity(investments, ToBrl, today),
            Rates = BuildRates(investments, institutionNames, ToBrl, cdi, today),
            GeneratedAt = _time.GetUtcNow().UtcDateTime
        };
    }

    private static string RateLabel(Investment i) =>
        AccountTypeRules.IsVariableIncome(i.AccountType)
            ? "Mercado"
            : i.Currency == Currency.BRL
                ? $"{i.CdiPercentage:0.##}% CDI"
                : $"{i.AnnualRatePercent:0.##}% a.a.";

    internal static LiquiditySummary BuildLiquidity(List<Investment> investments, Func<Investment, decimal> toBrl, DateTime today)
    {
        var summary = new LiquiditySummary();
        var locked = new SortedDictionary<(int, int), LiquidityBucket>();
        foreach (var inv in investments)
        {
            var brl = toBrl(inv);
            if (AccountTypeRules.IsVariableIncome(inv.AccountType))
            {
                summary.MarketBrl += brl;
            }
            else if (inv.MaturityDate.HasValue && inv.MaturityDate.Value.Date > today)
            {
                var key = (inv.MaturityDate.Value.Year, inv.MaturityDate.Value.Month);
                if (!locked.TryGetValue(key, out var bucket))
                    locked[key] = bucket = new LiquidityBucket { Year = key.Item1, Month = key.Item2 };
                bucket.AmountBrl += brl;
                bucket.Names.Add(inv.Name);
            }
            else
            {
                summary.ImmediateBrl += brl;
            }
        }

        summary.Locked = locked.Values.ToList();
        return summary;
    }

    internal static List<HoldingRate> BuildRates(
        List<Investment> investments,
        IReadOnlyDictionary<Guid, string> institutionNames,
        Func<Investment, decimal> toBrl,
        decimal? cdi,
        DateTime today)
    {
        // A plain CDB at 100% of the CDI held one year pays 17.5% IR: that is the yardstick.
        decimal? cdiNet = cdi.HasValue ? cdi.Value * (1 - 0.175m) : null;

        return investments
            .Select(inv =>
            {
                var gross = PortfolioReturnEstimator.GrossAnnualPercent(inv, cdi);
                var ir = gross.HasValue ? PortfolioReturnEstimator.ExpectedIrPercent(inv) : 0m;
                decimal? net = gross.HasValue ? Math.Round(gross.Value * (1 - ir / 100m), 2) : null;
                var isVariable = AccountTypeRules.IsVariableIncome(inv.AccountType);
                var liquidity = isVariable ? "market"
                    : inv.MaturityDate.HasValue && inv.MaturityDate.Value.Date > today ? "maturity"
                    : "D+0";
                return new HoldingRate
                {
                    InvestmentId = inv.Id,
                    Name = inv.Name,
                    Institution = institutionNames.GetValueOrDefault(inv.FinancialInstitutionId, ""),
                    Currency = inv.Currency.ToString(),
                    AccountType = inv.AccountType.ToString(),
                    Amount = inv.Amount,
                    AmountBrl = toBrl(inv),
                    CdiPercentage = inv.Currency == Currency.BRL && !isVariable ? inv.CdiPercentage : null,
                    GrossAnnualPercent = gross.HasValue ? Math.Round(gross.Value, 2) : null,
                    IrPercent = ir,
                    NetAnnualPercent = net,
                    NetVsCdiPercent = net.HasValue && inv.Currency == Currency.BRL && cdiNet is > 0
                        ? Math.Round(net.Value / cdiNet.Value * 100m, 1)
                        : null,
                    IsIncomeTaxExempt = inv.IsIncomeTaxExempt,
                    MaturityDate = inv.MaturityDate,
                    Liquidity = liquidity,
                    DaysSinceUpdate = Math.Max(0, (int)(today - inv.UpdatedDate.Date).TotalDays)
                };
            })
            .OrderByDescending(r => r.NetAnnualPercent ?? decimal.MinValue)
            .ThenByDescending(r => r.AmountBrl)
            .ToList();
    }

    private static string BuildPortfolioVerdict(
        decimal? estimated,
        decimal? cdi,
        decimal? ipca,
        decimal? excessCdi,
        decimal? excessIpca)
    {
        if (estimated is null)
            return "Sem taxa estimada para a carteira ativa.";
        if (excessIpca is < 0)
            return $"Carteira projetada abaixo da inflação ({ipca:F2}% IPCA). Revisar alocação.";
        if (excessCdi is >= 0.5m)
            return $"Carteira projetada acima do CDI (+{excessCdi:F2} pp vs CDI {cdi:F2}%).";
        if (excessCdi is <= -0.5m)
            return $"Carteira projetada abaixo do CDI ({excessCdi:F2} pp). Ainda acima da inflação.";
        return $"Carteira em linha com o CDI (~{cdi:F2}% a.a.).";
    }
}
