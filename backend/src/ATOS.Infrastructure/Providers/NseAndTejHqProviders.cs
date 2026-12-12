using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Providers;

/// <summary>
/// Real NSE India public equity API provider.
/// </summary>
public sealed class NseIndiaDataProvider : IMarketDataProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly ProviderEndpointOptions _options;

    public NseIndiaDataProvider(IResilientHttpExecutor http, IOptions<ProvidersOptions> providers)
    {
        _http = http;
        _options = providers.Value.NseIndia;
    }

    public string ProviderName => "NSE Bhavcopy";
    public int Priority => 2;
    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BaseUrl);
    public bool SupportsLiveQuotes => true;
    public bool SupportsHistoricalCandles => false;

    public async Task<MarketQuoteSnapshot?> FetchQuoteAsync(string symbol, string exchange, string correlationId, CancellationToken ct = default)
    {
        if (!IsEnabled) return null;
        var sym = symbol.ToUpperInvariant();
        var url = $"{_options.BaseUrl.TrimEnd('/')}/api/quote-equity?symbol={Uri.EscapeDataString(sym)}";

        var res = await _http.SendAsync(ProviderName, _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            req.Headers.TryAddWithoutValidation("Referer", $"{_options.BaseUrl.TrimEnd('/')}/get-quotes/equity?symbol={sym}");
            return req;
        }, cacheKey: $"nse:quote:{sym}", correlationId: correlationId, ct: ct);

        if (!res.Success) return null;

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            if (!doc.RootElement.TryGetProperty("priceInfo", out var priceInfo)) return null;

            var ltp = priceInfo.GetProperty("lastPrice").GetDecimal();
            var prevClose = priceInfo.GetProperty("previousClose").GetDecimal();
            var open = priceInfo.GetProperty("open").GetDecimal();
            var intra = priceInfo.GetProperty("intraDayHighLow");
            var high = intra.GetProperty("max").GetDecimal();
            var low = intra.GetProperty("min").GetDecimal();
            var vwap = priceInfo.TryGetProperty("vwap", out var vw) ? vw.GetDecimal() : ltp;
            var chgPct = prevClose > 0 ? Math.Round(((ltp - prevClose) / prevClose) * 100m, 2) : 0m;

            long totalBuy = 0, totalSell = 0;
            if (doc.RootElement.TryGetProperty("preOpenMarket", out var pre))
            {
                if (pre.TryGetProperty("totalBuyQuantity", out var tb)) totalBuy = tb.GetInt64();
                if (pre.TryGetProperty("totalSellQuantity", out var ts)) totalSell = ts.GetInt64();
            }

            return new MarketQuoteSnapshot
            {
                Symbol = sym,
                Exchange = exchange,
                Ltp = ltp,
                Open = open,
                High = high,
                Low = low,
                PreviousClose = prevClose,
                ChangePercent = chgPct,
                Vwap = vwap,
                TotalBuyQuantity = totalBuy,
                TotalSellQuantity = totalSell,
                BidAskImbalance = (totalBuy + totalSell) > 0
                    ? Math.Round(((decimal)(totalBuy - totalSell) / (totalBuy + totalSell)) * 100m, 2)
                    : 0m,
                Trend = chgPct >= 0.45m ? "Bullish" : chgPct <= -0.45m ? "Bearish" : "Sideways",
                UpdatedAtUtc = DateTime.UtcNow
            };
        }
        catch
        {
            return null;
        }
    }

    public Task<IReadOnlyList<MarketCandle>> FetchCandlesAsync(string symbol, string timeframe, int count, string correlationId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<MarketCandle>>(Array.Empty<MarketCandle>());
}

/// <summary>
/// Configurable TejHQ historical OHLCV provider.
/// </summary>
public sealed class TejHqDataProvider : IMarketDataProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly ProviderEndpointOptions _options;

    public TejHqDataProvider(IResilientHttpExecutor http, IOptions<ProvidersOptions> providers)
    {
        _http = http;
        _options = providers.Value.TejHq;
    }

    public string ProviderName => "TejHQ";
    public int Priority => 3;
    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BaseUrl);
    public bool SupportsLiveQuotes => false;
    public bool SupportsHistoricalCandles => true;

    public Task<MarketQuoteSnapshot?> FetchQuoteAsync(string symbol, string exchange, string correlationId, CancellationToken ct = default) =>
        Task.FromResult<MarketQuoteSnapshot?>(null);

    public async Task<IReadOnlyList<MarketCandle>> FetchCandlesAsync(string symbol, string timeframe, int count, string correlationId, CancellationToken ct = default)
    {
        if (!IsEnabled) return Array.Empty<MarketCandle>();
        var sym = symbol.ToUpperInvariant();
        var url = $"{_options.BaseUrl.TrimEnd('/')}/v1/candles/{sym}?interval={timeframe}&limit={count}";

        var res = await _http.SendAsync(ProviderName, _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_options.ApiKey}");
            return req;
        }, cacheKey: $"tejhq:candles:{sym}:{timeframe}", correlationId: correlationId, ct: ct);

        if (!res.Success) return Array.Empty<MarketCandle>();

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.GetProperty("candles");

            var list = new List<MarketCandle>();
            foreach (var bar in arr.EnumerateArray())
            {
                list.Add(new MarketCandle
                {
                    Symbol = sym,
                    Exchange = "NSE",
                    Timeframe = timeframe,
                    TimestampUtc = bar.GetProperty("timestamp").GetDateTime(),
                    Open = bar.GetProperty("open").GetDecimal(),
                    High = bar.GetProperty("high").GetDecimal(),
                    Low = bar.GetProperty("low").GetDecimal(),
                    Close = bar.GetProperty("close").GetDecimal(),
                    Volume = bar.GetProperty("volume").GetInt64(),
                    Provider = ProviderName
                });
            }
            return list;
        }
        catch
        {
            return Array.Empty<MarketCandle>();
        }
    }
}
