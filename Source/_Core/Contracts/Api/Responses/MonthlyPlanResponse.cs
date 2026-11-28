namespace WealthLedger.Contracts.Api.Responses;

/// <summary>The recurring monthly plan: what goes out (by category), what comes in, and what is left.</summary>
public class MonthlyPlanResponse
{
    public int Year { get; set; }
    public int Month { get; set; }

    /// <summary>Manual expenses/debts active in the month (positive amounts).</summary>
    public List<MonthlyPlanItem> Items { get; set; } = [];
    public List<MonthlyPlanCategory> Categories { get; set; } = [];

    /// <summary>Sum of <see cref="Items"/>.</summary>
    public decimal TotalExpenses { get; set; }
    /// <summary>Card installments due in the month (from OFX imports), kept apart from the plan.</summary>
    public decimal CardInstallments { get; set; }
    public decimal IncomeGross { get; set; }
    public decimal IncomeTax { get; set; }
    public decimal IncomeNet { get; set; }
    public decimal ExtraIncome { get; set; }
    /// <summary>Manual income items from the schedule (positive).</summary>
    public decimal OtherIncome { get; set; }
    /// <summary>IncomeNet + ExtraIncome + OtherIncome − TotalExpenses − CardInstallments.</summary>
    public decimal Surplus { get; set; }
    /// <summary>USD/BRL used for the income (live PTAX when available, else the income profile's rate).</summary>
    public decimal? UsdBrlUsed { get; set; }
    public bool HasIncomeProfile { get; set; }

    /// <summary>Items that end within the next 3 months (so they can be renewed before they silently disappear).</summary>
    public int EndingSoonCount { get; set; }

    /// <summary>The next 12 months starting at <see cref="Year"/>/<see cref="Month"/>.</summary>
    public List<MonthlyPlanMonth> Months { get; set; } = [];
}

public class MonthlyPlanItem
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string ItemType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int StartYear { get; set; }
    public int StartMonth { get; set; }
    public int? EndYear { get; set; }
    public int? EndMonth { get; set; }
    public bool OpenEnded { get; set; }
    /// <summary>Months left including the plan month; null when open-ended.</summary>
    public int? MonthsLeft { get; set; }
}

public class MonthlyPlanCategory
{
    public string Category { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public decimal SharePercent { get; set; }
    public int Count { get; set; }
}

public class MonthlyPlanMonth
{
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal Expenses { get; set; }
    public decimal CardInstallments { get; set; }
    public decimal Income { get; set; }
    public decimal Surplus { get; set; }
    public Dictionary<string, decimal> ByCategory { get; set; } = [];
}
