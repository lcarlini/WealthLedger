using System.Net.Http;
using System.Text.Json;
using WealthLedger.Application.Services;
using WealthLedger.Contracts.Api.Responses;
using WealthLedger.Infrastructure.Backup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace WealthLedger.Infrastructure.Services;

public class MarketDataService : IMarketDataService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MarketDataService> _logger;

    private static readonly TimeSpan FxCacheTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan IndicesCacheTtl = TimeSpan.FromHours(24);

    /// <summary>After a failed fetch, wait this long before calling the provider again (unless forced).</summary>
    internal static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(5);

    private static MarketDataCache _cache = new();

    private readonly IConfiguration? _configuration;
    private readonly IAppSettingsService? _settings;
    private readonly DatabaseLocation? _location;
    private readonly TimeProvider _time;

    public MarketDataService(
        IHttpClientFactory httpClientFactory,
        ILogger<MarketDataService> logger,
        IConfiguration? configuration = null,
        IAppSettingsService? settings = null,
        DatabaseLocation? location = null,
        TimeProvider? time = null)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _configuration = configuration;
        _settings = settings;
        _location = location;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Tests only: forget everything cached in this process.</summary>
    internal static void ResetCacheForTests()
    {
        _cache = new MarketDataCache();
        _persistLoaded = 0;
    }

    public async Task<MarketDataResponse> GetMarketDataAsync(bool forceRefresh = false)
    {
        var client = _httpClientFactory.CreateClient();
        // Offline or slow providers must not hold a dashboard request for the 100 s default.
        client.Timeout = TimeSpan.FromSeconds(10);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "WealthLedger/1.0");

        var now = _time.GetUtcNow().UtcDateTime;
        LoadPersistedFxOnce();

        if (_cache.NeedFxRefresh(now, forceRefresh))
        {
            try
            {
                var (u, e, quoteDate) = await FetchFxAsync(client, now);
                if (u > 0 && e > 0)
                {
                    _cache.SetFx(u, e, quoteDate, now);
                    PersistFx(u, e, quoteDate, now);
                }
                else
                {
                    _cache.MarkFxFailure(now);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FX fetch failed, using cache");
                _cache.MarkFxFailure(now);
            }
        }

        if (_cache.NeedIndicesRefresh(now, forceRefresh))
        {
            try
            {
                var (s, i, p, dt) = await FetchIndicesAsync(client);
                if (s.HasValue)
                {
                    _cache.SetIndices(s, i, p, dt ?? now);
                }
                else
                {
                    _cache.MarkIndicesFailure(now);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Indices fetch failed, using cache");
                _cache.MarkIndicesFailure(now);
            }
        }

        // ── Bitcoin + Fed ──
        if (_cache.NeedCryptoRefresh(now, forceRefresh))
        {
            try
            {
                var (b, f) = await FetchCryptoAndFedAsync(client);
                _cache.SetCrypto(b, f, now);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "BTC/Fed fetch failed, using cache");
                _cache.SetCrypto(null, null, now);
            }
        }

        var snap = _cache.Snapshot();
        // "From cache" means stale: older than the normal refresh window (the provider failed, or the rate came
        // from the saved file). A value fetched a few minutes ago is just fresh.
        var fxFromCache = snap.FxFetchedAt is null || now - snap.FxFetchedAt.Value > FxCacheTtl;
        var indicesFromCache = snap.IndicesUpdated is null || now - snap.IndicesUpdated.Value > IndicesCacheTtl;
        return new MarketDataResponse
        {
            UsdBrl = snap.UsdBrl ?? 0,
            EurBrl = snap.EurBrl ?? 0,
            SelicPercentPerYear = snap.Selic,
            IpcaPercentPerYear = snap.Ipca,
            PoupancaPercentPerYear = snap.Poupanca,
            BtcUsd = snap.BtcUsd,
            FedFundsRate = snap.FedFundsRate,
            LastUpdatedFx = snap.FxQuoteDate,
            FxFetchedAt = snap.FxFetchedAt,
            LastUpdatedIndices = snap.IndicesUpdated,
            FxFromCache = fxFromCache,
            IndicesFromCache = indicesFromCache,
            FxUnavailable = !(snap.UsdBrl > 0) || !(snap.EurBrl > 0)
        };
    }

    // ── Last good FX on disk ─────────────────────────────────────────────

    private static int _persistLoaded;

    private sealed record PersistedFx(decimal UsdBrl, decimal EurBrl, DateTime QuoteDate, DateTime FetchedAt);

    private void LoadPersistedFxOnce()
    {
        if (_location is null || Interlocked.Exchange(ref _persistLoaded, 1) == 1)
            return;
        try
        {
            if (!File.Exists(_location.MarketCachePath)) return;
            var saved = JsonSerializer.Deserialize<PersistedFx>(File.ReadAllText(_location.MarketCachePath));
            if (saved is { UsdBrl: > 0, EurBrl: > 0 })
                _cache.SeedFx(saved.UsdBrl, saved.EurBrl, saved.QuoteDate);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the saved exchange rates");
        }
    }

    private void PersistFx(decimal usd, decimal eur, DateTime quoteDate, DateTime fetchedAt)
    {
        if (_location is null) return;
        try
        {
            var tmp = _location.MarketCachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new PersistedFx(usd, eur, quoteDate, fetchedAt)));
            File.Move(tmp, _location.MarketCachePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the exchange rates");
        }
    }

    /// <summary>
    /// PTAX for today, walking back over weekends and holidays. A network failure stops the walk at once:
    /// an older date will not answer either, and 7 days × 2 calls × 10 s would block the dashboard for minutes.
    /// </summary>
    private async Task<(decimal usd, decimal eur, DateTime quoteDate)> FetchFxAsync(HttpClient client, DateTime nowUtc)
    {
        var date = LocalClock.Today(_time);
        for (int i = 0; i < 7; i++)
        {
            var dateStr = date.ToString("MM-dd-yyyy");
            var usdUrl = $"https://olinda.bcb.gov.br/olinda/servico/PTAX/versao/v1/odata/CotacaoDolarDia(dataCotacao=@dataCotacao)?@dataCotacao='{dateStr}'&$format=json";
            var eurUrl = $"https://olinda.bcb.gov.br/olinda/servico/PTAX/versao/v1/odata/CotacaoMoedaDia(moeda=@moeda,dataCotacao=@dataCotacao)?@moeda='EUR'&@dataCotacao='{dateStr}'&$format=json";

            var usd = ParseUsd(await client.GetStringAsync(usdUrl));
            if (usd > 0)
            {
                var eur = ParseEur(await client.GetStringAsync(eurUrl));
                if (eur > 0)
                    return (usd, eur, date);
            }

            date = date.AddDays(-1);
        }

        return (0, 0, nowUtc);
    }

    internal static decimal ParseUsd(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("value", out var val) && val.GetArrayLength() > 0 &&
                val[0].TryGetProperty("cotacaoVenda", out var cv))
                return cv.GetDecimal();
        }
        catch (JsonException)
        {
        }

        return 0;
    }

    internal static decimal ParseEur(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            decimal eur = 0;
            if (doc.RootElement.TryGetProperty("value", out var ev))
            {
                foreach (var item in ev.EnumerateArray())
                {
                    if (!item.TryGetProperty("cotacaoVenda", out var rate)) continue;
                    eur = rate.GetDecimal();
                    if (item.TryGetProperty("tipoBoletim", out var tb) && tb.GetString() == "Fechamento PTAX")
                        break;
                }
            }

            return eur;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Fetches actual Selic Meta, IPCA 12-month accumulated, and TR from the
    /// BCB SGS (Sistema Gerenciador de Séries Temporais) API, then computes
    /// the annualised Poupança yield.
    /// </summary>
    private async Task<(decimal? selic, decimal? ipca, decimal? poupanca, DateTime? updated)> FetchIndicesAsync(HttpClient client)
    {
        decimal? selic = null;
        decimal? ipca = null;
        decimal? tr = null;

        try
        {
            // ── Selic Meta (target rate set by COPOM) ── series 432
            selic = await FetchSgsSeriesValueAsync(client, 432);
            _logger.LogInformation("BCB SGS Selic Meta: {Selic}", selic);

            // ── IPCA acumulado em 12 meses ── series 13522
            ipca = await FetchSgsSeriesValueAsync(client, 13522);
            _logger.LogInformation("BCB SGS IPCA 12m: {Ipca}", ipca);

            // ── TR (Taxa Referencial) mensal ── series 226
            tr = await FetchSgsSeriesValueAsync(client, 226);
            _logger.LogInformation("BCB SGS TR mensal: {Tr}", tr);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Indices fetch failed");
            return (null, null, null, null);
        }

        // ── Poupança (annualised) ──
        decimal? poupanca = null;
        if (selic.HasValue)
        {
            if (selic.Value > 8.5m)
            {
                // Rule: 0.5% a.m. + TR
                var trMonthly = tr ?? 0m;
                var monthlyRate = 0.5m + trMonthly; // e.g. 0.5 + 0.1695 = 0.6695%
                poupanca = Math.Round(
                    ((decimal)Math.Pow((double)(1m + monthlyRate / 100m), 12) - 1m) * 100m, 2);
            }
            else
            {
                // Rule: 70% of Selic + TR
                var selicMonthly = ((decimal)Math.Pow((double)(1m + selic.Value / 100m), 1.0 / 12.0) - 1m) * 100m;
                var trMonthly = tr ?? 0m;
                var monthlyRate = selicMonthly * 0.7m + trMonthly;
                poupanca = Math.Round(
                    ((decimal)Math.Pow((double)(1m + monthlyRate / 100m), 12) - 1m) * 100m, 2);
            }
        }

        return (selic, ipca, poupanca, DateTime.UtcNow);
    }

    /// <summary>
    /// Reads the latest value from a BCB SGS time series.
    /// URL pattern: https://api.bcb.gov.br/dados/serie/bcdata.sgs.{id}/dados/ultimos/1?formato=json
    /// Response:    [{"data":"dd/mm/yyyy","valor":"X.XX"}]
    /// </summary>
    private async Task<decimal?> FetchSgsSeriesValueAsync(HttpClient client, int seriesId)
    {
        var url = $"https://api.bcb.gov.br/dados/serie/bcdata.sgs.{seriesId}/dados/ultimos/1?formato=json";
        var json = await client.GetStringAsync(url);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
        {
            var valorStr = root[0].GetProperty("valor").GetString();
            if (!string.IsNullOrEmpty(valorStr) &&
                decimal.TryParse(valorStr.Replace(",", "."),
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>
    /// Fetches Bitcoin price from CoinGecko and US Fed Funds Rate from FRED (St. Louis Fed).
    /// </summary>
    private async Task<(decimal? btcUsd, decimal? fedRate)> FetchCryptoAndFedAsync(HttpClient client)
    {
        decimal? btcUsd = null;
        decimal? fedRate = null;

        try
        {
            // Bitcoin price from CoinGecko (no API key needed)
            var btcJson = await client.GetStringAsync(
                "https://api.coingecko.com/api/v3/simple/price?ids=bitcoin&vs_currencies=usd");
            using var btcDoc = JsonDocument.Parse(btcJson);
            if (btcDoc.RootElement.TryGetProperty("bitcoin", out var btcObj) &&
                btcObj.TryGetProperty("usd", out var btcVal))
            {
                btcUsd = btcVal.GetDecimal();
            }
            _logger.LogInformation("CoinGecko BTC/USD: {BtcUsd}", btcUsd);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "BTC price fetch failed");
        }

        // FRED requires a personal API key (free); "DEMO_KEY" is not valid there. Skip the call when none is set.
        var fredKey = _settings is null ? null : await _settings.GetSecretAsync(AppSecret.FredApiKey);
        if (string.IsNullOrWhiteSpace(fredKey))
            fredKey = _configuration?["MarketData:FredApiKey"];
        if (!string.IsNullOrWhiteSpace(fredKey))
        {
            try
            {
                var fredUrl = "https://api.stlouisfed.org/fred/series/observations?series_id=FEDFUNDS&sort_order=desc&limit=1&file_type=json&api_key="
                              + Uri.EscapeDataString(fredKey.Trim());
                var fedJson = await client.GetStringAsync(fredUrl);
                using var fedDoc = JsonDocument.Parse(fedJson);
                if (fedDoc.RootElement.TryGetProperty("observations", out var obs) &&
                    obs.GetArrayLength() > 0)
                {
                    var valStr = obs[0].GetProperty("value").GetString();
                    if (!string.IsNullOrEmpty(valStr) && valStr != "." &&
                        decimal.TryParse(valStr, System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out var val))
                    {
                        fedRate = val;
                    }
                }
                _logger.LogInformation("FRED Fed Funds Rate: {FedRate}", fedRate);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Fed Funds rate fetch failed");
            }
        }

        return (btcUsd, fedRate);
    }

    internal sealed record CacheSnapshot(
        decimal? UsdBrl, decimal? EurBrl, DateTime? FxQuoteDate, DateTime? FxFetchedAt,
        decimal? Selic, decimal? Ipca, decimal? Poupanca, DateTime? IndicesUpdated,
        decimal? BtcUsd, decimal? FedFundsRate);

    /// <summary>
    /// Freshness is measured from when we fetched, not from the quote date: on weekends PTAX is days old,
    /// and measuring from the quote date made every request call the Central Bank again.
    /// </summary>
    private sealed class MarketDataCache
    {
        private decimal? _usdBrl, _eurBrl;
        private DateTime? _fxQuoteDate, _fxFetchedAt, _fxFailedAt;
        private decimal? _selic, _ipca, _poupanca;
        private DateTime? _indicesUpdated, _indicesFetchedAt, _indicesFailedAt;
        private decimal? _btcUsd, _fedFundsRate;
        private DateTime? _cryptoFetchedAt;
        private readonly object _lock = new();

        private static bool InBackoff(DateTime? failedAt, DateTime now) =>
            failedAt.HasValue && now - failedAt.Value < FailureBackoff;

        public bool NeedFxRefresh(DateTime now, bool force)
        {
            lock (_lock)
            {
                if (force) return true;
                if (InBackoff(_fxFailedAt, now)) return false;
                return !_fxFetchedAt.HasValue || now - _fxFetchedAt.Value > FxCacheTtl;
            }
        }

        public bool NeedIndicesRefresh(DateTime now, bool force)
        {
            lock (_lock)
            {
                if (force) return true;
                if (InBackoff(_indicesFailedAt, now)) return false;
                return !_indicesFetchedAt.HasValue || now - _indicesFetchedAt.Value > IndicesCacheTtl;
            }
        }

        public bool NeedCryptoRefresh(DateTime now, bool force)
        {
            lock (_lock)
                return force || !_cryptoFetchedAt.HasValue || now - _cryptoFetchedAt.Value > FxCacheTtl;
        }

        public void SetFx(decimal usd, decimal eur, DateTime quoteDate, DateTime fetchedAt)
        {
            lock (_lock)
            {
                _usdBrl = usd;
                _eurBrl = eur;
                _fxQuoteDate = quoteDate;
                _fxFetchedAt = fetchedAt;
                _fxFailedAt = null;
            }
        }

        /// <summary>Rates loaded from disk: usable, but always refreshed on the next request.</summary>
        public void SeedFx(decimal usd, decimal eur, DateTime quoteDate)
        {
            lock (_lock)
            {
                if (_usdBrl.HasValue) return;
                _usdBrl = usd;
                _eurBrl = eur;
                _fxQuoteDate = quoteDate;
            }
        }

        public void MarkFxFailure(DateTime now)
        {
            lock (_lock) _fxFailedAt = now;
        }

        public void SetIndices(decimal? selic, decimal? ipca, decimal? poupanca, DateTime fetchedAt)
        {
            lock (_lock)
            {
                if (selic.HasValue) _selic = selic;
                if (ipca.HasValue) _ipca = ipca;
                if (poupanca.HasValue) _poupanca = poupanca;
                _indicesUpdated = fetchedAt;
                _indicesFetchedAt = fetchedAt;
                _indicesFailedAt = null;
            }
        }

        public void MarkIndicesFailure(DateTime now)
        {
            lock (_lock) _indicesFailedAt = now;
        }

        public void SetCrypto(decimal? btcUsd, decimal? fedRate, DateTime fetchedAt)
        {
            lock (_lock)
            {
                if (btcUsd.HasValue) _btcUsd = btcUsd;
                if (fedRate.HasValue) _fedFundsRate = fedRate;
                _cryptoFetchedAt = fetchedAt;
            }
        }

        public CacheSnapshot Snapshot()
        {
            lock (_lock)
                return new CacheSnapshot(_usdBrl, _eurBrl, _fxQuoteDate, _fxFetchedAt,
                    _selic, _ipca, _poupanca, _indicesUpdated, _btcUsd, _fedFundsRate);
        }
    }
}
