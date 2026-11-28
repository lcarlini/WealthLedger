namespace WealthLedger.Contracts.Api.Requests;

/// <summary>
/// "From this month on the amount is X": the old item ends the month before, a new one continues from here,
/// so past months keep the old value.
/// </summary>
public class ChangeScheduleItemRequest
{
    public int Year { get; set; }
    public int Month { get; set; }
    /// <summary>Positive amount; the sign follows the item type (expenses are stored negative).</summary>
    public decimal Amount { get; set; }
    public string? Name { get; set; }
    public string? Category { get; set; }
}

/// <summary>Stop an item after the given month (inclusive).</summary>
public class EndScheduleItemRequest
{
    public int Year { get; set; }
    public int Month { get; set; }
}
