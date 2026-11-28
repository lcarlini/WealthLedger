using WealthLedger.Contracts.Domain;

namespace WealthLedger.Infrastructure.Services;

/// <summary>
/// Month arithmetic for cash-flow schedule items. <c>NumberOfMonths &lt;= 0</c> means the item is open-ended:
/// it keeps repeating until it is ended or changed, so recurring expenses never silently expire.
/// </summary>
public static class ScheduleMath
{
    public static int Index(int year, int month) => year * 12 + (month - 1);

    public static (int Year, int Month) FromIndex(int index) => (index / 12, index % 12 + 1);

    public static bool IsOpenEnded(CashFlowScheduleItem item) => item.NumberOfMonths <= 0;

    /// <summary>Last month the item applies to, or null when it is open-ended.</summary>
    public static (int Year, int Month)? EndMonth(CashFlowScheduleItem item) =>
        IsOpenEnded(item) ? null : FromIndex(Index(item.StartYear, item.StartMonth) + item.NumberOfMonths - 1);

    public static bool IsActiveInMonth(CashFlowScheduleItem item, int year, int month)
    {
        var idx = Index(year, month);
        var start = Index(item.StartYear, item.StartMonth);
        if (idx < start) return false;
        return IsOpenEnded(item) || idx < start + item.NumberOfMonths;
    }

    /// <summary>Sum of |amount| for every remaining month from (fromYear, fromMonth) on. Open-ended items count up to <paramref name="horizonMonths"/>.</summary>
    public static decimal SumFrom(CashFlowScheduleItem item, int fromYear, int fromMonth, int horizonMonths)
    {
        var from = Index(fromYear, fromMonth);
        var start = Math.Max(from, Index(item.StartYear, item.StartMonth));
        var endExclusive = IsOpenEnded(item)
            ? from + horizonMonths
            : Math.Min(Index(item.StartYear, item.StartMonth) + item.NumberOfMonths, from + horizonMonths);
        var months = Math.Max(0, endExclusive - start);
        return months * Math.Abs(item.AmountPerMonth);
    }
}
