using System.Text;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Providers;

/// <summary>
/// Real Yahoo Finance chart and NSE-wide screener provider for live quotes, OHLCV bars, and top-return gainers.
/// </summary>
public sealed class YahooFinanceDataProvider : IMarketDataProvider, IMarketMoverDiscoveryProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly YahooFinanceOptions _options;
    private readonly IHttpClientFactory? _httpFactory;

    public YahooFinanceDataProvider(
        IResilientHttpExecutor http,
        IOptions<ProvidersOptions> providers,
        IHttpClientFactory? httpFactory = null)
    {
        _http = http;
        _options = providers.Value.YahooFinance;
        _httpFactory = httpFactory;
    }

    public string ProviderName => "Yahoo Finance";
    public int Priority => 1;
    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BaseUrl);
    public bool SupportsLiveQuotes => true;
    public bool SupportsHistoricalCandles => true;

    public async Task<IReadOnlyList<(MarketQuoteSnapshot Quote, string CompanyName)>> FetchTopNseGainersAsync(
        int count,
        decimal minChangePercent,
        long minVolume,
        decimal minPriceInr,
        string correlationId,
        CancellationToken ct = default)
    {
        if (!IsEnabled || _httpFactory == null) return Array.Empty<(MarketQuoteSnapshot, string)>();

        try
        {
            var client = _httpFactory.CreateClient("YahooScreener");
            client.Timeout = TimeSpan.FromSeconds(Math.Max(5, _options.TimeoutSeconds));
            if (!client.DefaultRequestHeaders.UserAgent.Any())
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", _options.UserAgent);
            }

            if (!string.IsNullOrWhiteSpace(_options.ScreenerCookieUrl))
            {
                try { await client.GetAsync(_options.ScreenerCookieUrl, ct); } catch { }
            }

            var crumbUrl = $"{_options.BaseUrl.TrimEnd('/')}{_options.ScreenerCrumbPath}";
            var crumbResp = await client.GetAsync(crumbUrl, ct);
            if (!crumbResp.IsSuccessStatusCode) return Array.Empty<(MarketQuoteSnapshot, string)>();
            var crumb = (await crumbResp.Content.ReadAsStringAsync(ct)).Trim();
            if (string.IsNullOrWhiteSpace(crumb)) return Array.Empty<(MarketQuoteSnapshot, string)>();

            var queryPayload = JsonSerializer.Serialize(new
            {
                size = Math.Clamp(count * 3, 15, 50),
                offset = 0,
                sortField = "percentchange",
                sortType = "DESC",
                quoteType = "EQUITY",
                query = new
                {
                    operator_ = "AND",
                    operands = new object[]
                    {
                        new { @operator = "EQ", operands = new object[] { "exchange", "NSI" } },
                        new { @operator = "GT", operands = new object[] { "percentchange", minChangePercent } },
                        new { @operator = "GT", operands = new object[] { "dayvolume", minVolume } }
                    }
                }
            }).Replace("\"operator_\"", "\"operator\"");

            var sep = _options.ScreenerPath.Contains('?') ? "&" : "?";
            var screenerUrl = $"{_options.BaseUrl.TrimEnd('/')}{_options.ScreenerPath}{sep}crumb={Uri.EscapeDataString(crumb)}";
            using var postReq = new HttpRequestMessage(HttpMethod.Post, screenerUrl)
            {
                Content = new StringContent(queryPayload, Encoding.UTF8, "application/json")
            };
            var postResp = await client.SendAsync(postReq, ct);
            if (!postResp.IsSuccessStatusCode) return Array.Empty<(MarketQuoteSnapshot, string)>();

            var body = await postResp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("finance", out var fin)
                || !fin.TryGetProperty("result", out var resArr)
                || resArr.GetArrayLength() == 0
                || !resArr[0].TryGetProperty("quotes", out var quotesArr))
            {
                return Array.Empty<(MarketQuoteSnapshot, string)>();
            }

            var winners = new List<(MarketQuoteSnapshot Quote, string CompanyName)>();
            foreach (var item in quotesArr.EnumerateArray())
            {
                var rawSym = item.TryGetProperty("symbol", out var symProp) ? symProp.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(rawSym)) continue;
                var sym = rawSym.EndsWith(_options.ExchangeSuffix, StringComparison.OrdinalIgnoreCase)
                    ? rawSym[..^_options.ExchangeSuffix.Length].ToUpperInvariant()
                    : rawSym.ToUpperInvariant();

                var price = item.TryGetProperty("regularMarketPrice", out var pProp) && pProp.ValueKind == JsonValueKind.Number
                    ? pProp.GetDecimal() : 0m;
                if (price < minPriceInr) continue;

                var chgPct = item.TryGetProperty("regularMarketChangePercent", out var cProp) && cProp.ValueKind == JsonValueKind.Number
                    ? Math.Round(cProp.GetDecimal(), 2) : 0m;
                if (chgPct < minChangePercent) continue;

                var prevClose = item.TryGetProperty("regularMarketPreviousClose", out var pcProp) && pcProp.ValueKind == JsonValueKind.Number
                    ? pcProp.GetDecimal() : (chgPct > -99m ? Math.Round(price / (1m + chgPct / 100m), 2) : price);
                var open = item.TryGetProperty("regularMarketOpen", out var oProp) && oProp.ValueKind == JsonValueKind.Number
                    ? oProp.GetDecimal() : prevClose;
                var high = item.TryGetProperty("regularMarketDayHigh", out var hProp) && hProp.ValueKind == JsonValueKind.Number
                    ? hProp.GetDecimal() : price;
                var low = item.TryGetProperty("regularMarketDayLow", out var lProp) && lProp.ValueKind == JsonValueKind.Number
                    ? lProp.GetDecimal() : price;
                var vol = item.TryGetProperty("regularMarketVolume", out var vProp) && vProp.ValueKind == JsonValueKind.Number
                    ? vProp.GetInt64() : 0L;
                var companyName = item.TryGetProperty("shortName", out var nProp) ? (nProp.GetString() ?? sym) : sym;

                winners.Add((new MarketQuoteSnapshot
                {
                    Symbol = sym,
                    Exchange = "NSE",
                    Ltp = Math.Round(price, 2),
                    Open = Math.Round(open, 2),
                    High = Math.Round(high, 2),
                    Low = Math.Round(low, 2),
                    PreviousClose = Math.Round(prevClose, 2),
                    ChangePercent = chgPct,
                    Volume = vol,
                    Vwap = Math.Round((high + low + price) / 3m, 2),
                    Trend = "Bullish",
                    UpdatedAtUtc = DateTime.UtcNow
                }, companyName));
            }

            return winners
                .OrderByDescending(w => w.Quote.ChangePercent)
                .Take(count)
                .ToList();
        }
        catch
        {
            return Array.Empty<(MarketQuoteSnapshot, string)>();
        }
    }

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
