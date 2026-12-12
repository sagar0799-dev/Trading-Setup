using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Providers;

/// <summary>
/// Real Yahoo Finance chart API provider for NSE/BSE live quotes and historical OHLCV bars.
/// </summary>
public sealed class YahooFinanceDataProvider : IMarketDataProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly YahooFinanceOptions _options;

    public YahooFinanceDataProvider(IResilientHttpExecutor http, IOptions<ProvidersOptions> providers)
    {
        _http = http;
        _options = providers.Value.YahooFinance;
    }

    public string ProviderName => "Yahoo Finance";
    public int Priority => 1;
    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BaseUrl);
    public bool SupportsLiveQuotes => true;
    public bool SupportsHistoricalCandles => true;

    public async Task<MarketQuoteSnapshot?> FetchQuoteAsync(string symbol, string exchange, string correlationId, CancellationToken ct = default)
    {
        if (!IsEnabled) return null;
        var ticker = $"{symbol.ToUpperInvariant()}{_options.ExchangeSuffix}";
        var url = $"{_options.BaseUrl.TrimEnd('/')}/v8/finance/chart/{ticker}?interval=1m&range=1d";
        var res = await _http.SendAsync(ProviderName, _options, () => new HttpRequestMessage(HttpMethod.Get, url),
            cacheKey: $"yf:quote:{ticker}", correlationId: correlationId, ct: ct);

        if (!res.Success) return null;

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            var result = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
            var meta = result.GetProperty("meta");

            var ltp = meta.TryGetProperty("regularMarketPrice", out var rmp) ? rmp.GetDecimal() : 0m;
            if (ltp <= 0) return null;

            var prevClose = meta.TryGetProperty("chartPreviousClose", out var pcp) ? pcp.GetDecimal() : ltp;
            var high = meta.TryGetProperty("regularMarketDayHigh", out var rdh) ? rdh.GetDecimal() : ltp;
            var low = meta.TryGetProperty("regularMarketDayLow", out var rdl) ? rdl.GetDecimal() : ltp;
            var vol = meta.TryGetProperty("regularMarketVolume", out var rmv) ? rmv.GetInt64() : 0L;
            var chgPct = prevClose > 0 ? Math.Round(((ltp - prevClose) / prevClose) * 100m, 2) : 0m;

            return new MarketQuoteSnapshot
            {
                Symbol = symbol.ToUpperInvariant(),
                Exchange = exchange,
                Ltp = Math.Round(ltp, 2),
                Open = Math.Round(prevClose, 2),
                High = Math.Round(high, 2),
                Low = Math.Round(low, 2),
                PreviousClose = Math.Round(prevClose, 2),
                ChangePercent = chgPct,
                Volume = vol,
                Vwap = Math.Round((high + low + ltp) / 3m, 2),
                Trend = chgPct >= 0.45m ? "Bullish" : chgPct <= -0.45m ? "Bearish" : "Sideways",
                UpdatedAtUtc = DateTime.UtcNow
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<MarketCandle>> FetchCandlesAsync(string symbol, string timeframe, int count, string correlationId, CancellationToken ct = default)
    {
        if (!IsEnabled) return Array.Empty<MarketCandle>();

        var sym = symbol.ToUpperInvariant();
        var ticker = $"{sym}{_options.ExchangeSuffix}";
        var range = timeframe is "1d" or "1wk" ? "1y" : "5d";
        var url = $"{_options.BaseUrl.TrimEnd('/')}/v8/finance/chart/{ticker}?interval={timeframe}&range={range}";

        var res = await _http.SendAsync(ProviderName, _options, () => new HttpRequestMessage(HttpMethod.Get, url),
            cacheKey: $"yf:candles:{ticker}:{timeframe}", correlationId: correlationId, ct: ct);

        if (!res.Success) return Array.Empty<MarketCandle>();

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            var result = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
            var timestamps = result.GetProperty("timestamp");
            var quote = result.GetProperty("indicators").GetProperty("quote")[0];
            var opens = quote.GetProperty("open");
            var highs = quote.GetProperty("high");
            var lows = quote.GetProperty("low");
            var closes = quote.GetProperty("close");
            var volumes = quote.GetProperty("volume");

            var list = new List<MarketCandle>();
            var len = timestamps.GetArrayLength();
            for (int i = Math.Max(0, len - count); i < len; i++)
            {
                if (opens[i].ValueKind == JsonValueKind.Null || closes[i].ValueKind == JsonValueKind.Null) continue;
                list.Add(new MarketCandle
                {
                    Symbol = sym,
                    Exchange = "NSE",
                    Timeframe = timeframe,
                    TimestampUtc = DateTimeOffset.FromUnixTimeSeconds(timestamps[i].GetInt64()).UtcDateTime,
                    Open = Math.Round(opens[i].GetDecimal(), 2),
                    High = Math.Round(highs[i].GetDecimal(), 2),
                    Low = Math.Round(lows[i].GetDecimal(), 2),
                    Close = Math.Round(closes[i].GetDecimal(), 2),
                    Volume = volumes[i].ValueKind == JsonValueKind.Number ? volumes[i].GetInt64() : 0L,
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
