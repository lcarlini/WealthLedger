using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WealthLedger.Application.Services;
using WealthLedger.Contracts.Api.Responses;
using WealthLedger.Contracts.Domain;
using WealthLedger.Contracts.Domain.Enums;
using WealthLedger.Infrastructure.Backup;
using WealthLedger.Infrastructure.Data;
using WealthLedger.Infrastructure.Repositories;
using WealthLedger.Infrastructure.Services;
using Xunit;

namespace WealthLedger.Infrastructure.Tests;

internal sealed class FakeMarketData(decimal usd, decimal eur, decimal? selic = 15m, decimal? ipca = 4.5m) : IMarketDataService
{
    public Task<MarketDataResponse> GetMarketDataAsync(bool forceRefresh = false) => Task.FromResult(new MarketDataResponse
    {
        UsdBrl = usd,
        EurBrl = eur,
        SelicPercentPerYear = selic,
        IpcaPercentPerYear = ipca,
        FxUnavailable = usd <= 0 || eur <= 0
    });
}

public sealed class ScheduleMathTests
{
    private static CashFlowScheduleItem Item(int y, int m, int months, decimal amount = -100) =>
        new() { StartYear = y, StartMonth = m, NumberOfMonths = months, AmountPerMonth = amount, ItemType = CashFlowItemType.Expense };

    [Fact]
    public void Open_ended_items_never_expire()
    {
        var item = Item(2026, 12, 0);
        Assert.False(ScheduleMath.IsActiveInMonth(item, 2026, 11));
        Assert.True(ScheduleMath.IsActiveInMonth(item, 2026, 12));
        Assert.True(ScheduleMath.IsActiveInMonth(item, 2040, 5));
        Assert.Null(ScheduleMath.EndMonth(item));
    }

    [Fact]
    public void Fixed_items_end_after_their_months_across_the_year_boundary()
    {
        var item = Item(2026, 3, 12);
        Assert.True(ScheduleMath.IsActiveInMonth(item, 2027, 2));
        Assert.False(ScheduleMath.IsActiveInMonth(item, 2027, 3));
        Assert.Equal((2027, 2), ScheduleMath.EndMonth(item));
    }

    [Fact]
    public void SumFrom_caps_open_ended_items_at_the_horizon()
    {
        Assert.Equal(1200m, ScheduleMath.SumFrom(Item(2026, 1, 0), 2027, 1, 12));
        // Only Nov and Dec 2026 remain from Nov on.
        Assert.Equal(200m, ScheduleMath.SumFrom(Item(2026, 1, 12), 2026, 11, 36));
    }
}

public sealed class CashFlowPlanTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private CashFlowScheduleService Create(out WealthLedgerDbContext db, IMarketDataService? market = null)
    {
        db = new WealthLedgerDbContext(new DbContextOptionsBuilder<WealthLedgerDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir.Path, "p.db")}").Options);
        db.Database.EnsureCreated();
        var uow = new UnitOfWork(db);
        var income = new IncomeService(new EfRepository<IncomeProfile>(db), new EfRepository<ExtraIncome>(db),
            new EfRepository<BusinessDayOverride>(db), uow);
        return new CashFlowScheduleService(new EfRepository<CashFlowScheduleItem>(db), new EfRepository<BankTransaction>(db),
            income, market, uow);
    }

    private static CashFlowScheduleItem Expense(string name, decimal amount, string? category, int y = 2026, int m = 12, int months = 0) => new()
    {
        Name = name, Category = category, ItemType = CashFlowItemType.Expense, AmountPerMonth = -amount,
        StartYear = y, StartMonth = m, NumberOfMonths = months, Source = CashFlowSource.Manual
    };

    [Fact]
    public async Task Plan_groups_open_ended_expenses_by_category_and_subtracts_them_from_income()
    {
        var service = Create(out var db, new FakeMarketData(5m, 6m));
        await using var _ = db;
        await service.UpsertAsync(Expense("Escola", 2720, "Escola"));
        await service.UpsertAsync(Expense("Material escolar", 450, "Escola"));
        await service.UpsertAsync(Expense("Mercado/restaurante", 3500, "Alimentação"));
        await service.UpsertAsync(Expense("Old", 999, "Casa", 2026, 3, 9)); // ended in Nov 2026
        db.IncomeProfiles.Add(new IncomeProfile { HourlyRateUsd = 10, HoursPerDay = 1, UsdBrlRate = 1, TaxPercent = 0 });
        await db.SaveChangesAsync();

        var plan = await service.GetMonthlyPlanAsync(2026, 12);

        Assert.Equal(6670m, plan.TotalExpenses);
        Assert.Equal(["Alimentação", "Escola"], plan.Categories.Select(c => c.Category).OrderBy(c => c));
        Assert.Equal(3170m, plan.Categories.Single(c => c.Category == "Escola").Total);
        Assert.All(plan.Items, i => Assert.True(i.OpenEnded));
        // Income uses the live USD/BRL (5), not the profile's 1: business days × 1 h × US$10 × 5.
        Assert.Equal(5m, plan.UsdBrlUsed);
        Assert.Equal(plan.IncomeNet - 6670m, plan.Surplus);
        Assert.Equal(12, plan.Months.Count);
        Assert.Equal(6670m, plan.Months[11].Expenses); // still there a year later
    }

    [Fact]
    public async Task Change_from_keeps_past_months_and_continues_open_ended()
    {
        var service = Create(out var db);
        await using var _ = db;
        var item = await service.UpsertAsync(Expense("Combustível", 300, "Carro", 2026, 3));

        var created = await service.ChangeFromAsync(item.Id, 2026, 12, 500, null, null);

        Assert.NotNull(created);
        var all = (await service.GetAllAsync()).ToList();
        var old = all.Single(i => i.Id == item.Id);
        Assert.Equal(9, old.NumberOfMonths); // Mar..Nov
        Assert.Equal(-500m, created!.AmountPerMonth);
        Assert.True(ScheduleMath.IsOpenEnded(created));
        Assert.Equal("Carro", created.Category);
        Assert.Equal(-300m, all.Where(i => ScheduleMath.IsActiveInMonth(i, 2026, 11)).Sum(i => i.AmountPerMonth));
        Assert.Equal(-500m, all.Where(i => ScheduleMath.IsActiveInMonth(i, 2030, 1)).Sum(i => i.AmountPerMonth));
    }

    [Fact]
    public async Task Change_from_the_first_month_updates_in_place()
    {
        var service = Create(out var db);
        await using var _ = db;
        var item = await service.UpsertAsync(Expense("Escola", 2700, "Escola"));

        await service.ChangeFromAsync(item.Id, 2026, 12, 2720, "Escola Maple", "Escola");

        var only = Assert.Single(await service.GetAllAsync());
        Assert.Equal(-2720m, only.AmountPerMonth);
        Assert.Equal("Escola Maple", only.Name);
    }

    [Fact]
    public async Task End_at_stops_an_open_ended_item_and_ending_before_start_deletes_it()
    {
        var service = Create(out var db);
        await using var _ = db;
        var a = await service.UpsertAsync(Expense("A", 100, null));
        var b = await service.UpsertAsync(Expense("B", 100, null));

        var ended = await service.EndAtAsync(a.Id, 2027, 6);
        await service.EndAtAsync(b.Id, 2026, 11);

        Assert.Equal(7, ended!.NumberOfMonths);
        Assert.Single(await service.GetAllAsync());
    }

    [Fact]
    public async Task Adding_the_same_card_purchase_twice_does_not_double_the_debits()
    {
        var service = Create(out var db);
        await using var _ = db;
        var import = new StatementImport { FileName = "c.ofx", Source = StatementSource.Card };
        db.StatementImports.Add(import);
        var tx = new BankTransaction
        {
            StatementImportId = import.Id, Date = new DateTime(2026, 3, 10), Amount = -100, Description = "LOJA - Parcela 2/5",
            InstallmentNumber = 2, InstallmentTotal = 5
        };
        db.BankTransactions.Add(tx);
        await db.SaveChangesAsync();

        var first = await service.AddFromCardInstallmentAsync(tx.Id);
        var second = await service.AddFromCardInstallmentAsync(tx.Id);
        var bulk = await service.AddAllFromCardInstallmentsAsync();

        Assert.Equal(first!.Id, second!.Id);
        Assert.Equal(0, bulk);
        Assert.Single(await service.GetAllAsync());
    }

    [Fact]
    public async Task Consolidated_card_rows_are_replaced_not_duplicated_when_run_again()
    {
        var service = Create(out var db);
        await using var _ = db;
        var import = new StatementImport { FileName = "c.ofx", Source = StatementSource.Card };
        db.StatementImports.Add(import);
        db.BankTransactions.Add(new BankTransaction
        {
            StatementImportId = import.Id, Date = new DateTime(2026, 3, 10), Amount = -50, Description = "X - Parcela 1/3",
            InstallmentNumber = 1, InstallmentTotal = 3
        });
        await db.SaveChangesAsync();

        await service.AddAllFromCardConsolidatedAsync();
        await service.AddAllFromCardConsolidatedAsync();

        var rows = (await service.GetAllAsync()).ToList();
        var row = Assert.Single(rows);
        Assert.Equal(2, row.NumberOfMonths);
        Assert.Equal(-50m, row.AmountPerMonth);
    }
}

public sealed class DashboardCurrencyTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private async Task<DashboardResponse> RunAsync(IMarketDataService market, params Investment[] investments)
    {
        var db = new WealthLedgerDbContext(new DbContextOptionsBuilder<WealthLedgerDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir.Path, "d.db")}").Options);
        await using var _ = db;
        db.Database.EnsureCreated();
        var bank = new FinancialInstitution { Name = "Bank" };
        db.FinancialInstitutions.Add(bank);
        foreach (var inv in investments)
        {
            inv.FinancialInstitutionId = bank.Id;
            inv.StartDate = new DateTime(2026, 1, 1);
            db.Investments.Add(inv);
        }

        await db.SaveChangesAsync();
        var tasks = new TaskService(new EfRepository<TaskItem>(db), new EfRepository<Investment>(db), new EfRepository<FinancialInstitution>(db));
        var service = new DashboardService(new EfRepository<FinancialInstitution>(db), new EfRepository<Investment>(db),
            new EfRepository<CashFlowScheduleItem>(db), tasks, market);
        return await service.GetDashboardAsync(3);
    }

    private static Investment Brl(decimal amount, decimal cdiPct, bool exempt = false) => new()
    {
        Name = $"BRL {cdiPct}", AccountType = AccountType.CheckingAccount, Currency = Currency.BRL, Amount = amount,
        PrincipalAmount = amount, CdiPercentage = cdiPct, IsIncomeTaxExempt = exempt, Status = InvestmentStatus.Active
    };

    private static Investment Foreign(Currency c, decimal amount, decimal rate) => new()
    {
        Name = c.ToString(), AccountType = AccountType.CheckingAccount, Currency = c, Amount = amount,
        PrincipalAmount = amount, AnnualRatePercent = rate, Status = InvestmentStatus.Active
    };

    [Fact]
    public async Task Totals_are_given_per_currency_and_in_each_currency()
    {
        var d = await RunAsync(new FakeMarketData(5m, 6m), Brl(1000, 100), Foreign(Currency.USD, 100, 3), Foreign(Currency.EUR, 50, 2));

        Assert.Equal(1800m, d.TotalAmount); // 1000 + 100×5 + 50×6
        Assert.Equal(360m, d.TotalUsd);
        Assert.Equal(300m, d.TotalEur);
        Assert.Equal(["BRL", "USD", "EUR"], d.ByCurrency.Select(c => c.Currency));
        var usd = d.ByCurrency.Single(c => c.Currency == "USD");
        Assert.Equal(100m, usd.NativeAmount);
        Assert.Equal(500m, usd.AmountBrl);
        Assert.Equal(27.8m, usd.SharePercent);
        Assert.False(d.FxUnavailable);
    }

    [Fact]
    public async Task Missing_fx_is_flagged_instead_of_silently_valuing_foreign_money_at_zero()
    {
        var d = await RunAsync(new FakeMarketData(0m, 0m), Brl(1000, 100), Foreign(Currency.USD, 100, 3));

        Assert.True(d.FxUnavailable);
        Assert.Equal(1000m, d.TotalAmount);
        Assert.Equal(0m, d.TotalUsd);
    }

    [Fact]
    public async Task Stocks_do_not_drag_down_the_fixed_income_rate_and_are_projected_flat()
    {
        var stock = new Investment
        {
            Name = "PETR4", AccountType = AccountType.Stock, Currency = Currency.BRL, Amount = 1000, PrincipalAmount = 1000,
            Ticker = "PETR4", Quantity = 10, AveragePrice = 100, Status = InvestmentStatus.Active
        };
        var d = await RunAsync(new FakeMarketData(5m, 6m, selic: 15.10m), Brl(1000, 100), stock);

        Assert.Equal(15m, d.CdiPercent);
        Assert.Equal(15m, d.EstimatedAnnualReturnPercent); // 100% CDI, unaffected by the stock
        Assert.Equal(0m, d.ExcessOverCdiPercent);
        Assert.Equal(2150m, d.ProjectedValue1Y); // 1000 × 1.15 + 1000 flat
        Assert.Equal(1000m, d.VariableIncomeAmount);
        Assert.Equal(1000m, d.Liquidity.MarketBrl);
    }

    [Fact]
    public async Task Net_rates_rank_an_exempt_box_above_a_taxed_one_with_a_higher_gross_rate()
    {
        var d = await RunAsync(new FakeMarketData(5m, 6m, selic: 15.10m), Brl(1000, 120), Brl(1000, 105, exempt: true));

        Assert.Equal("BRL 105", d.Rates[0].Name);
        Assert.Equal(15.75m, d.Rates[0].NetAnnualPercent);   // 15 × 1.05, no IR
        Assert.Equal(14.85m, d.Rates[1].NetAnnualPercent);   // 15 × 1.20 × (1 − 17.5%)
        Assert.Equal(127.3m, d.Rates[0].NetVsCdiPercent);
    }

    [Fact]
    public void Fixed_term_money_is_locked_until_its_maturity_month()
    {
        var cdb = new Investment { Name = "CDB", AccountType = AccountType.FixedTerm, Amount = 500, MaturityDate = new DateTime(2027, 5, 13) };
        var box = new Investment { Name = "Box", AccountType = AccountType.SavingsBox, Amount = 200 };

        var liq = DashboardService.BuildLiquidity([cdb, box], i => i.Amount, new DateTime(2026, 11, 28));

        Assert.Equal(200m, liq.ImmediateBrl);
        var bucket = Assert.Single(liq.Locked);
        Assert.Equal((2027, 5, 500m), (bucket.Year, bucket.Month, bucket.AmountBrl));
    }
}

/// <summary>Market data cache behaviour. Static cache, so everything runs in this one class.</summary>
public sealed class MarketDataCacheTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public MarketDataCacheTests() => MarketDataService.ResetCacheForTests();

    public void Dispose()
    {
        MarketDataService.ResetCacheForTests();
        _dir.Dispose();
    }

    private sealed class CountingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int FxCalls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host.Contains("olinda")) Interlocked.Increment(ref FxCalls);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Ok(HttpRequestMessage r)
    {
        var url = r.RequestUri!.ToString();
        if (url.Contains("CotacaoDolarDia")) return Json("""{"value":[{"cotacaoVenda":5.25}]}""");
        if (url.Contains("CotacaoMoedaDia")) return Json("""{"value":[{"cotacaoVenda":6.01,"tipoBoletim":"Abertura"},{"cotacaoVenda":6.10,"tipoBoletim":"Fechamento PTAX"}]}""");
        if (url.Contains("bcdata.sgs")) return Json("""[{"data":"01/11/2026","valor":"15.00"}]""");
        return Json("{}");
    }

    private MarketDataService Create(HttpMessageHandler handler, TimeProvider time) =>
        new(new Factory(handler), NullLogger<MarketDataService>.Instance, null, null,
            new DatabaseLocation(Path.Combine(_dir.Path, "wealthledger.db")), time);

    [Fact]
    public async Task Rates_are_cached_by_fetch_time_backed_off_after_failure_and_saved_to_disk()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 15, 0, 0, TimeSpan.Zero)); // a Saturday
        var handler = new CountingHandler(Ok);
        var service = Create(handler, time);

        var first = await service.GetMarketDataAsync();
        Assert.Equal(5.25m, first.UsdBrl);
        Assert.Equal(6.10m, first.EurBrl); // closing PTAX wins
        Assert.False(first.FxFromCache);
        var callsAfterFirst = handler.FxCalls;

        // Weekend: the quote date is old, but we fetched it just now, so no new call.
        time.Advance(TimeSpan.FromMinutes(10));
        var second = await service.GetMarketDataAsync();
        Assert.False(second.FxFromCache); // fresh, just served from memory
        Assert.Equal(callsAfterFirst, handler.FxCalls);

        // Forced refresh always calls.
        await service.GetMarketDataAsync(forceRefresh: true);
        Assert.True(handler.FxCalls > callsAfterFirst);

        // After a restart while offline, the saved rates are used instead of zero.
        MarketDataService.ResetCacheForTests();
        var offline = new CountingHandler(_ => throw new HttpRequestException("offline"));
        var restarted = Create(offline, time);
        var cached = await restarted.GetMarketDataAsync();
        Assert.Equal(5.25m, cached.UsdBrl);
        Assert.False(cached.FxUnavailable);
        Assert.True(cached.FxFromCache); // saved rate, not a fresh fetch
        Assert.Equal(1, offline.FxCalls); // stops at the first network error, no 7-day walk

        // Backoff: the next request within 5 minutes does not hit the network again.
        time.Advance(TimeSpan.FromMinutes(1));
        await restarted.GetMarketDataAsync();
        Assert.Equal(1, offline.FxCalls);
    }
}

public sealed class OfxDedupeTests
{
    [Fact]
    public void Dedupe_key_prefers_the_bank_id_and_falls_back_to_date_amount_description()
    {
        var d = new DateTime(2026, 3, 10, 14, 0, 0);
        Assert.Equal(OfxImportService.DedupeKey("ABC", d, -10.001m, "x"), OfxImportService.DedupeKey("ABC", d.Date, -10m, "other"));
        Assert.NotEqual(OfxImportService.DedupeKey("ABC", d, -10m, "x"), OfxImportService.DedupeKey("ABD", d, -10m, "x"));
        Assert.Equal(OfxImportService.DedupeKey(null, d, -10m, " loja "), OfxImportService.DedupeKey("", d, -10m, "LOJA"));
    }
}
