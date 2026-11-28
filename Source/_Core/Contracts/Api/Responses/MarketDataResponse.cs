namespace WealthLedger.Contracts.Api.Responses;

public class MarketDataResponse
{
    public decimal UsdBrl { get; set; }
    public decimal EurBrl { get; set; }
    public decimal? SelicPercentPerYear { get; set; }
    public decimal? IpcaPercentPerYear { get; set; }
    public decimal? PoupancaPercentPerYear { get; set; }
    public decimal? BtcUsd { get; set; }
    public decimal? FedFundsRate { get; set; }
    /// <summary>PTAX quote date (on weekends this is the last business day).</summary>
    public DateTime? LastUpdatedFx { get; set; }
    /// <summary>When the rates were last fetched from the Central Bank (UTC).</summary>
    public DateTime? FxFetchedAt { get; set; }
    public DateTime? LastUpdatedIndices { get; set; }
    public bool FxFromCache { get; set; }
    public bool IndicesFromCache { get; set; }
    /// <summary>No USD or EUR rate is known at all: foreign holdings cannot be valued.</summary>
    public bool FxUnavailable { get; set; }
}
