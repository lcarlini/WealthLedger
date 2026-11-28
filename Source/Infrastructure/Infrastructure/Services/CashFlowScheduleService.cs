using System.Globalization;
using System.Text.RegularExpressions;
using WealthLedger.Application.Repositories;
using WealthLedger.Application.Services;
using WealthLedger.Contracts.Api.Responses;
using WealthLedger.Contracts.Domain;
using WealthLedger.Contracts.Domain.Enums;

namespace WealthLedger.Infrastructure.Services;

public class CashFlowScheduleService : ICashFlowScheduleService
{
    private readonly IRepository<CashFlowScheduleItem> _repository;
    private readonly IRepository<BankTransaction> _transactionRepository;
    private readonly IIncomeService _incomeService;
    private readonly IMarketDataService? _marketData;
    private readonly IUnitOfWork? _unitOfWork;

    /// <summary>Months shown in the plan's look-ahead.</summary>
    private const int PlanMonths = 12;

    /// <summary>Category used for consolidated card rows created from OFX imports.</summary>
    public const string ConsolidatedCardName = "Cartao de Credito";

    private static readonly string[] MonthLabels =
        { "Jan", "Fev", "Mar", "Abr", "Mai", "Jun", "Jul", "Ago", "Set", "Out", "Nov", "Dez" };

    public CashFlowScheduleService(
        IRepository<CashFlowScheduleItem> repository,
        IRepository<BankTransaction> transactionRepository,
        IIncomeService incomeService,
        IMarketDataService? marketData = null,
        IUnitOfWork? unitOfWork = null)
    {
        _repository = repository;
        _transactionRepository = transactionRepository;
        _incomeService = incomeService;
        _marketData = marketData;
        _unitOfWork = unitOfWork;
    }

    public Task<IEnumerable<CashFlowScheduleItem>> GetAllAsync() => _repository.GetAllAsync();
    public Task<CashFlowScheduleItem?> GetAsync(Guid id) => _repository.GetAsync(id);
    public Task<CashFlowScheduleItem> UpsertAsync(CashFlowScheduleItem entity) => _repository.UpsertAsync(entity);
    public Task DeleteAsync(Guid id) => _repository.DeleteAsync(id);

    private Task InTransactionAsync(Func<Task> work) => _unitOfWork is null ? work() : _unitOfWork.ExecuteAsync(work);

    private static bool IsIncome(CashFlowItemType type) => type == CashFlowItemType.Income;

    private static bool IsPlanExpense(CashFlowScheduleItem item) =>
        item.ItemType is CashFlowItemType.Expense or CashFlowItemType.Debt;

    public static string CategoryOf(CashFlowScheduleItem item) =>
        string.IsNullOrWhiteSpace(item.Category) ? "Outros" : item.Category.Trim();

    public async Task<SimulationMatrixResponse> GetSimulationMatrixAsync(int fromYear, int fromMonth, int monthCount, decimal startingBalance = 0)
    {
        var items = (await _repository.GetAllAsync()).OrderBy(i => i.DisplayOrder).ThenBy(i => i.Name).ToList();
        var columns = new List<SimulationMonthColumn>();
        var fromIndex = ScheduleMath.Index(fromYear, fromMonth);
        for (int i = 0; i < monthCount; i++)
        {
            var (y, m) = ScheduleMath.FromIndex(fromIndex + i);
            columns.Add(new SimulationMonthColumn { Year = y, Month = m, Label = $"{MonthLabels[m - 1]} {y}" });
        }

        var rows = new List<SimulationRow>();

        // ── Income rows (computed from IncomeProfile) ──
        var incomeProfile = await GetIncomeProfileWithLiveRateAsync();
        if (incomeProfile != null)
        {
            var grossAmounts = new List<decimal?>();
            var taxAmounts = new List<decimal?>();
            foreach (var col in columns)
            {
                var (gross, tax, _) = await _incomeService.ComputeMonthlyIncomeAsync(col.Year, col.Month, incomeProfile);
                grossAmounts.Add(gross);
                taxAmounts.Add(-tax);
            }

            rows.Add(new SimulationRow { Id = Guid.Empty, Name = "Renda Bruta", ItemType = "IncomeGross", AmountsByMonth = grossAmounts });
            rows.Add(new SimulationRow { Id = Guid.Empty, Name = "Impostos Renda", ItemType = "IncomeTax", AmountsByMonth = taxAmounts });
        }

        // Extra income counts even without an income profile.
        foreach (var extra in await _incomeService.GetExtraIncomeAsync())
        {
            var extraAmounts = columns
                .Select(c => c.Year == extra.Year && c.Month == extra.Month ? extra.Amount : (decimal?)null)
                .ToList();
            if (extraAmounts.All(a => a is null)) continue;
            rows.Add(new SimulationRow { Id = extra.Id, Name = $"Extra: {extra.Description}", ItemType = "ExtraIncome", AmountsByMonth = extraAmounts });
        }

        // ── Schedule items ──
        foreach (var item in items)
        {
            var amounts = columns
                .Select(c => ScheduleMath.IsActiveInMonth(item, c.Year, c.Month) ? item.AmountPerMonth : (decimal?)null)
                .ToList();
            var end = ScheduleMath.EndMonth(item);
            if (end is not null && ScheduleMath.Index(end.Value.Year, end.Value.Month) < fromIndex)
                continue; // already finished before the window: history, not plan

            rows.Add(new SimulationRow
            {
                Id = item.Id,
                Name = item.Name,
                ItemType = item.ItemType.ToString(),
                Category = item.Category,
                OpenEnded = ScheduleMath.IsOpenEnded(item),
                AmountsByMonth = amounts
            });
        }

        var totalsPerMonth = new List<decimal>();
        var accumulated = new List<decimal>();
        decimal acc = startingBalance;
        for (int i = 0; i < monthCount; i++)
        {
            decimal sum = rows.Sum(r => r.AmountsByMonth[i] ?? 0);
            totalsPerMonth.Add(sum);
            acc += sum;
            accumulated.Add(acc);
        }

        return new SimulationMatrixResponse
        {
            StartingBalance = startingBalance,
            MonthColumns = columns,
            Rows = rows,
            TotalsPerMonth = totalsPerMonth,
            AccumulatedPerMonth = accumulated
        };
    }

    /// <summary>
    /// The income profile's USD/BRL is typed in by hand and goes stale; use today's PTAX when it is available.
    /// Returns a copy, so the stored profile is never changed.
    /// </summary>
    private async Task<IncomeProfile?> GetIncomeProfileWithLiveRateAsync()
    {
        var profile = await _incomeService.GetProfileAsync();
        if (profile is null) return null;
        var copy = new IncomeProfile
        {
            Id = profile.Id,
            HourlyRateUsd = profile.HourlyRateUsd,
            HoursPerDay = profile.HoursPerDay,
            UsdBrlRate = profile.UsdBrlRate,
            TaxPercent = profile.TaxPercent
        };

        if (_marketData is not null)
        {
            try
            {
                var market = await _marketData.GetMarketDataAsync();
                if (market.UsdBrl > 0) copy.UsdBrlRate = market.UsdBrl;
            }
            catch
            {
                // Keep the profile's own rate.
            }
        }

        return copy;
    }

    // ── Monthly plan ─────────────────────────────────────────────────────

    public async Task<MonthlyPlanResponse> GetMonthlyPlanAsync(int year, int month)
    {
        var items = (await _repository.GetAllAsync()).ToList();
        var profile = await GetIncomeProfileWithLiveRateAsync();
        var extras = (await _incomeService.GetExtraIncomeAsync()).ToList();
        var planIndex = ScheduleMath.Index(year, month);

        var active = items
            .Where(i => IsPlanExpense(i) && ScheduleMath.IsActiveInMonth(i, year, month))
            .Select(i =>
            {
                var end = ScheduleMath.EndMonth(i);
                return new MonthlyPlanItem
                {
                    Id = i.Id,
                    Name = i.Name,
                    Category = CategoryOf(i),
                    ItemType = i.ItemType.ToString(),
                    Amount = Math.Abs(i.AmountPerMonth),
                    StartYear = i.StartYear,
                    StartMonth = i.StartMonth,
                    EndYear = end?.Year,
                    EndMonth = end?.Month,
                    OpenEnded = end is null,
                    MonthsLeft = end is null ? null : ScheduleMath.Index(end.Value.Year, end.Value.Month) - planIndex + 1
                };
            })
            .OrderBy(i => i.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(i => i.Amount)
            .ToList();

        var total = active.Sum(i => i.Amount);
        var categories = active
            .GroupBy(i => i.Category, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new MonthlyPlanCategory
            {
                Category = g.First().Category,
                Total = g.Sum(i => i.Amount),
                Count = g.Count(),
                SharePercent = total > 0 ? Math.Round(g.Sum(i => i.Amount) / total * 100m, 1) : 0
            })
            .OrderByDescending(c => c.Total)
            .ToList();

        var months = new List<MonthlyPlanMonth>();
        for (int k = 0; k < PlanMonths; k++)
        {
            var (y, m) = ScheduleMath.FromIndex(planIndex + k);
            var monthItems = items.Where(i => ScheduleMath.IsActiveInMonth(i, y, m)).ToList();
            var expenses = monthItems.Where(IsPlanExpense).Sum(i => Math.Abs(i.AmountPerMonth));
            var card = monthItems.Where(i => i.ItemType == CashFlowItemType.CardInstallment).Sum(i => Math.Abs(i.AmountPerMonth));
            var otherIncome = monthItems.Where(i => IsIncome(i.ItemType)).Sum(i => Math.Abs(i.AmountPerMonth));
            decimal net = 0;
            if (profile is not null)
                (_, _, net) = await _incomeService.ComputeMonthlyIncomeAsync(y, m, profile);
            var extra = extras.Where(e => e.Year == y && e.Month == m).Sum(e => e.Amount);
            var income = net + extra + otherIncome;

            months.Add(new MonthlyPlanMonth
            {
                Year = y,
                Month = m,
                Expenses = expenses,
                CardInstallments = card,
                Income = income,
                Surplus = income - expenses - card,
                ByCategory = monthItems.Where(IsPlanExpense)
                    .GroupBy(CategoryOf, StringComparer.CurrentCultureIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Sum(i => Math.Abs(i.AmountPerMonth)))
            });
        }

        decimal gross = 0, tax = 0, netIncome = 0;
        if (profile is not null)
            (gross, tax, netIncome) = await _incomeService.ComputeMonthlyIncomeAsync(year, month, profile);
        var first = months[0];
        var extraNow = extras.Where(e => e.Year == year && e.Month == month).Sum(e => e.Amount);
        var otherNow = first.Income - netIncome - extraNow;

        return new MonthlyPlanResponse
        {
            Year = year,
            Month = month,
            Items = active,
            Categories = categories,
            TotalExpenses = total,
            CardInstallments = first.CardInstallments,
            IncomeGross = gross,
            IncomeTax = tax,
            IncomeNet = netIncome,
            ExtraIncome = extraNow,
            OtherIncome = otherNow,
            Surplus = first.Surplus,
            UsdBrlUsed = profile?.UsdBrlRate,
            HasIncomeProfile = profile is not null,
            EndingSoonCount = active.Count(i => i.MonthsLeft is <= 3),
            Months = months
        };
    }

    /// <summary>
    /// "From (year, month) the amount is X". Past months keep the old value: the item is split in two.
    /// Changing from the item's first month (or earlier) just updates it in place.
    /// </summary>
    public async Task<CashFlowScheduleItem?> ChangeFromAsync(Guid id, int year, int month, decimal amount, string? name, string? category)
    {
        var item = await _repository.GetAsync(id);
        if (item is null) return null;

        var signed = IsIncome(item.ItemType) ? Math.Abs(amount) : -Math.Abs(amount);
        var newName = string.IsNullOrWhiteSpace(name) ? item.Name : name.Trim();
        var newCategory = category is null ? item.Category : (string.IsNullOrWhiteSpace(category) ? null : category.Trim());

        var start = ScheduleMath.Index(item.StartYear, item.StartMonth);
        var from = ScheduleMath.Index(year, month);
        var now = DateTime.UtcNow;

        if (from <= start)
        {
            item.AmountPerMonth = signed;
            item.Name = newName;
            item.Category = newCategory;
            item.UpdatedDate = now;
            return await _repository.UpsertAsync(item);
        }

        if (!ScheduleMath.IsOpenEnded(item) && from >= start + item.NumberOfMonths)
            throw new ArgumentException("The item has already ended before that month.");

        CashFlowScheduleItem? created = null;
        await InTransactionAsync(async () =>
        {
            var remaining = ScheduleMath.IsOpenEnded(item) ? 0 : start + item.NumberOfMonths - from;
            item.NumberOfMonths = from - start;
            item.UpdatedDate = now;
            await _repository.UpsertAsync(item);

            created = await _repository.UpsertAsync(new CashFlowScheduleItem
            {
                Name = newName,
                Category = newCategory,
                ItemType = item.ItemType,
                AmountPerMonth = signed,
                StartYear = year,
                StartMonth = month,
                NumberOfMonths = remaining,
                Source = item.Source,
                BankTransactionId = item.BankTransactionId,
                DisplayOrder = item.DisplayOrder,
                CreatedDate = now,
                UpdatedDate = now
            });
        });
        return created;
    }

    /// <summary>Stops the item after (year, month), inclusive. Ending before it starts deletes it.</summary>
    public async Task<CashFlowScheduleItem?> EndAtAsync(Guid id, int year, int month)
    {
        var item = await _repository.GetAsync(id);
        if (item is null) return null;

        var start = ScheduleMath.Index(item.StartYear, item.StartMonth);
        var last = ScheduleMath.Index(year, month);
        if (last < start)
        {
            await _repository.DeleteAsync(id);
            return null;
        }

        var months = last - start + 1;
        if (!ScheduleMath.IsOpenEnded(item) && months >= item.NumberOfMonths)
            return item; // already ends on or before that month

        item.NumberOfMonths = months;
        item.UpdatedDate = DateTime.UtcNow;
        return await _repository.UpsertAsync(item);
    }

    private static readonly Regex ParcelaRegex =
        new(@"\s*-?\s*[Pp]arcela\s+\d+\s*/\s*\d+\s*$", RegexOptions.Compiled);

    public async Task<IEnumerable<ProposedCardInstallmentResponse>> GetProposedCardInstallmentsAsync()
    {
        var all = await _transactionRepository.GetAllAsync();
        var now = DateTime.UtcNow;

        // Find all transactions that have installment info and still have remaining payments
        var withInstallments = all
            .Where(t => t.InstallmentTotal.HasValue && t.InstallmentTotal.Value > 0
                        && t.InstallmentNumber.HasValue && t.InstallmentNumber.Value > 0
                        && t.InstallmentNumber.Value < t.InstallmentTotal.Value) // still has remaining
            .ToList();

        // For each unique installment series, keep the one with the highest installment number
        // (most recent billing). Group by cleaned description + total + approximate amount.
        var grouped = withInstallments
            .GroupBy(t => new
            {
                CleanDesc = CleanInstallmentDescription(t.Description),
                t.InstallmentTotal,
                AbsAmount = Math.Round(Math.Abs(t.Amount), 2)
            })
            .Select(g =>
            {
                // Pick the transaction with the highest installment number (latest billed)
                var latest = g.OrderByDescending(x => x.InstallmentNumber).ThenByDescending(x => x.Date).First();
                var remaining = latest.InstallmentTotal!.Value - latest.InstallmentNumber!.Value;

                // Start month = next month after the latest transaction date
                var startDate = latest.Date.AddMonths(1);

                return new ProposedCardInstallmentResponse
                {
                    BankTransactionId = latest.Id,
                    Description = g.Key.CleanDesc,
                    AmountPerMonth = Math.Abs(latest.Amount),
                    StartYear = startDate.Year,
                    StartMonth = startDate.Month,
                    RemainingInstallments = remaining,
                    InstallmentNumber = latest.InstallmentNumber ?? 0,
                    InstallmentTotal = latest.InstallmentTotal ?? 0
                };
            })
            .Where(p => p.RemainingInstallments > 0)
            .OrderByDescending(p => p.AmountPerMonth)
            .ToList();

        return grouped;
    }

    /// <summary>
    /// Strips "- Parcela X/Y" suffix from descriptions for cleaner display.
    /// </summary>
    private static string CleanInstallmentDescription(string description)
    {
        return ParcelaRegex.Replace(description, "").Trim();
    }

    /// <summary>
    /// Adds one card purchase's remaining installments. Adding the same purchase twice returns the existing row
    /// instead of doubling the planned debits.
    /// </summary>
    public async Task<CashFlowScheduleItem?> AddFromCardInstallmentAsync(Guid bankTransactionId)
    {
        var tx = await _transactionRepository.GetAsync(bankTransactionId);
        if (tx == null || !tx.InstallmentTotal.HasValue || !tx.InstallmentNumber.HasValue) return null;

        var remaining = tx.InstallmentTotal.Value - tx.InstallmentNumber.Value;
        if (remaining <= 0) return null;

        var existingItems = (await _repository.GetAllAsync()).ToList();
        var already = existingItems.FirstOrDefault(i => i.BankTransactionId == bankTransactionId);
        if (already != null) return already;

        // Start month = next month after the transaction date
        var startDate = tx.Date.AddMonths(1);
        var amount = tx.Amount < 0 ? tx.Amount : -tx.Amount;
        var cleanName = CleanInstallmentDescription(tx.Description);
        if (cleanName.Length > 50) cleanName = cleanName[..50];

        // Same purchase seen in another statement (different transaction id, same series).
        var sameSeries = existingItems.FirstOrDefault(i =>
            i.Source == CashFlowSource.FromCardImport && i.BankTransactionId != null &&
            string.Equals(i.Name, cleanName, StringComparison.OrdinalIgnoreCase) &&
            Math.Round(Math.Abs(i.AmountPerMonth), 2) == Math.Round(Math.Abs(amount), 2) &&
            ScheduleMath.IsActiveInMonth(i, startDate.Year, startDate.Month));
        if (sameSeries != null) return sameSeries;

        var order = existingItems.Count > 0 ? existingItems.Max(i => i.DisplayOrder) + 1 : 0;

        var item = new CashFlowScheduleItem
        {
            Name = cleanName,
            Category = "Cartão",
            ItemType = CashFlowItemType.CardInstallment,
            AmountPerMonth = amount,
            StartYear = startDate.Year,
            StartMonth = startDate.Month,
            NumberOfMonths = remaining,
            Source = CashFlowSource.FromCardImport,
            BankTransactionId = bankTransactionId,
            DisplayOrder = order,
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };
        return await _repository.UpsertAsync(item);
    }

    public async Task<int> AddAllFromCardInstallmentsAsync()
    {
        var proposed = (await GetProposedCardInstallmentsAsync()).ToList();
        var before = (await _repository.GetAllAsync()).Select(i => i.Id).ToHashSet();
        int count = 0;
        foreach (var p in proposed)
        {
            var result = await AddFromCardInstallmentAsync(p.BankTransactionId);
            if (result != null && !before.Contains(result.Id)) count++;
        }
        return count;
    }

    /// <summary>
    /// One "Cartao de Credito" row per run of months with the same total. Running it again replaces the
    /// consolidated rows it created before (from the first proposed month on), so totals are never doubled.
    /// Purchases already added one by one are left out.
    /// </summary>
    public async Task<int> AddAllFromCardConsolidatedAsync()
    {
        var existingItems = (await _repository.GetAllAsync()).ToList();
        var individuallyAdded = existingItems
            .Where(i => i.BankTransactionId.HasValue)
            .Select(i => i.BankTransactionId!.Value)
            .ToHashSet();

        var proposed = (await GetProposedCardInstallmentsAsync())
            .Where(p => !individuallyAdded.Contains(p.BankTransactionId))
            .ToList();
        if (proposed.Count == 0) return 0;

        // Build a month-by-month total for all proposed installments
        var monthTotals = new SortedDictionary<(int year, int month), decimal>();
        foreach (var p in proposed)
        {
            var startIdx = ScheduleMath.Index(p.StartYear, p.StartMonth);
            for (int i = 0; i < p.RemainingInstallments; i++)
            {
                var key = ScheduleMath.FromIndex(startIdx + i);
                monthTotals[key] = monthTotals.GetValueOrDefault(key) - p.AmountPerMonth; // negative for expenses
            }
        }

        if (monthTotals.Count == 0) return 0;

        var firstIdx = ScheduleMath.Index(monthTotals.Keys.First().year, monthTotals.Keys.First().month);
        var previousConsolidated = existingItems
            .Where(i => i.Source == CashFlowSource.FromCardImport && i.BankTransactionId == null &&
                        i.ItemType == CashFlowItemType.CardInstallment &&
                        ScheduleMath.Index(i.StartYear, i.StartMonth) >= firstIdx)
            .ToList();

        int created = 0;
        await InTransactionAsync(async () =>
        {
            foreach (var old in previousConsolidated)
                await _repository.DeleteAsync(old.Id);

            var order = existingItems.Count > 0 ? existingItems.Max(i => i.DisplayOrder) + 1 : 0;
            var entries = monthTotals.ToList();
            int idx = 0;
            while (idx < entries.Count)
            {
                var startKey = entries[idx].Key;
                var amount = entries[idx].Value;
                var startIndex = ScheduleMath.Index(startKey.year, startKey.month);
                int count = 1;
                // Group consecutive months with same amount
                while (idx + count < entries.Count)
                {
                    var next = entries[idx + count];
                    if (ScheduleMath.Index(next.Key.year, next.Key.month) == startIndex + count && next.Value == amount)
                        count++;
                    else
                        break;
                }

                await _repository.UpsertAsync(new CashFlowScheduleItem
                {
                    Name = ConsolidatedCardName,
                    Category = "Cartão",
                    ItemType = CashFlowItemType.CardInstallment,
                    AmountPerMonth = amount,
                    StartYear = startKey.year,
                    StartMonth = startKey.month,
                    NumberOfMonths = count,
                    Source = CashFlowSource.FromCardImport,
                    DisplayOrder = order++,
                    CreatedDate = DateTime.UtcNow,
                    UpdatedDate = DateTime.UtcNow,
                });
                created++;
                idx += count;
            }
        });

        return created;
    }
}
