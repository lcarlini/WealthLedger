using WealthLedger.Contracts.Api.Responses;

namespace WealthLedger.Application.Services;

public interface IMarketDataService
{
    /// <param name="forceRefresh">Skip the cache and the failure backoff (the dashboard refresh button).</param>
    Task<MarketDataResponse> GetMarketDataAsync(bool forceRefresh = false);
}
