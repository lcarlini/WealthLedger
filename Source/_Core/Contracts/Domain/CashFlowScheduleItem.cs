using WealthLedger.Contracts.Domain.Enums;

namespace WealthLedger.Contracts.Domain;

public class CashFlowScheduleItem : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public CashFlowItemType ItemType { get; set; }
    public decimal AmountPerMonth { get; set; }
    public int StartYear { get; set; }
    public int StartMonth { get; set; }
    /// <summary>How many months the item lasts. 0 = open-ended (repeats until ended or changed).</summary>
    public int NumberOfMonths { get; set; }
    /// <summary>Free-text group for the monthly plan (Escola, Casa, Carro…).</summary>
    public string? Category { get; set; }
    public CashFlowSource Source { get; set; }
    public Guid? BankTransactionId { get; set; }
    public int DisplayOrder { get; set; }
}
