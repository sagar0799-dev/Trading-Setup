using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Infrastructure.Services;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Providers;

/// <summary>
/// Pre-wired Groww Trading API v1 market data provider for NSE/BSE live quotes and historical OHLCV candles.
/// Activates automatically whenever a Groww Access Token is configured or connected in GrowwSessionStore.
/// </summary>
public sealed class GrowwDataProvider : IMarketDataProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly GrowwSessionStore _session;
    private readonly GrowwProviderOptions _options;
    private readonly TradingDefaultsOptions _defaults;

    public GrowwDataProvider(
        IResilientHttpExecutor http,
        GrowwSessionStore session,
        IOptions<ProvidersOptions> providers,
        IOptions<TradingDefaultsOptions> defaults)
    {
        _http = http;
        _session = session;
        _options = providers.Value.Groww;
        _defaults = defaults.Value;
    }

    public string ProviderName => "Groww API";
    public int Priority => 0;
    public bool IsEnabled => _options.Enabled
        && !string.IsNullOrWhiteSpace(_options.BaseUrl)
        && !string.IsNullOrWhiteSpace(ResolveToken());
    public bool SupportsLiveQuotes => true;
    public bool SupportsHistoricalCandles => true;

    private string? ResolveToken()
    {
        var sessionToken = _session.AccessToken;
        if (!string.IsNullOrWhiteSpace(sessionToken)) return sessionToken.Trim();
        return string.IsNullOrWhiteSpace(_options.ApiKey) ? null : _options.ApiKey.Trim();
    }

    private HttpRequestMessage BuildGetRequest(string url, string token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.TryAddWithoutValidation("X-API-VERSION", _options.ApiVersion);
        return req;
    }

    public async Task<MarketQuoteSnapshot?> FetchQuoteAsync(string symbol, string exchange, string correlationId, CancellationToken ct = default)
    {
        var token = ResolveToken();
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.BaseUrl) || string.IsNullOrWhiteSpace(token))
            return null;

        var sym = symbol.ToUpperInvariant();
        var exch = string.IsNullOrWhiteSpace(exchange) ? _defaults.DefaultExchange : exchange.ToUpperInvariant();
        var segment = string.IsNullOrWhiteSpace(_session.Segment) ? _options.DefaultSegment : _session.Segment;
        var url = $"{_options.BaseUrl.TrimEnd('/')}/live-data/quote?exchange={Uri.EscapeDataString(exch)}&segment={Uri.EscapeDataString(segment)}&trading_symbol={Uri.EscapeDataString(sym)}";

        var res = await _http.SendAsync(ProviderName, _options, () => BuildGetRequest(url, token),
            cacheKey: $"groww:quote:{exch}:{sym}", correlationId: correlationId, ct: ct);

        if (!res.Success) return null;

        return ParseQuoteJson(res.Body, sym, exch);
    }

    public async Task<IReadOnlyList<MarketCandle>> FetchCandlesAsync(string symbol, string timeframe, int count, string correlationId, CancellationToken ct = default)
    {
        var token = ResolveToken();
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.BaseUrl) || string.IsNullOrWhiteSpace(token))
            return Array.Empty<MarketCandle>();

        var sym = symbol.ToUpperInvariant();
        var segment = string.IsNullOrWhiteSpace(_session.Segment) ? _options.DefaultSegment : _session.Segment;
        var intervalMins = timeframe switch
        {
            "1m" => 1,
            "5m" => 5,
            "15m" => 15,
            "30m" => 30,
            "1h" or "60m" => 60,
            "1d" => 1440,
            _ => 5
        };

        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        var lookbackDays = intervalMins >= 1440 ? 365 : 5;
        var startIst = istNow.AddDays(-lookbackDays);

        var url = $"{_options.BaseUrl.TrimEnd('/')}/historical/candle/range" +
                  $"?exchange={Uri.EscapeDataString(_defaults.DefaultExchange)}" +
                  $"&segment={Uri.EscapeDataString(segment)}" +
                  $"&trading_symbol={Uri.EscapeDataString(sym)}" +
                  $"&start_time={Uri.EscapeDataString(startIst.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}" +
                  $"&end_time={Uri.EscapeDataString(istNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}" +
                  $"&interval_in_minutes={intervalMins}";

        var res = await _http.SendAsync(ProviderName, _options, () => BuildGetRequest(url, token),
            cacheKey: $"groww:candles:{sym}:{timeframe}", correlationId: correlationId, ct: ct);

        if (!res.Success) return Array.Empty<MarketCandle>();

        return ParseCandlesJson(res.Body, sym, timeframe, count);
    }

    public static MarketQuoteSnapshot? ParseQuoteJson(string json, string symbol, string exchange)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("status", out var statusProp) &&
                string.Equals(statusProp.GetString(), "FAILURE", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var payload = root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object ? p : root;

            var ltp = ReadDecimal(payload, "last_price", "ltp", "lastTradedPrice");
            if (ltp <= 0m) return null;

            var ohlc = payload.TryGetProperty("ohlc", out var ohlcEl) && ohlcEl.ValueKind == JsonValueKind.Object
                ? ohlcEl
                : payload;

            var open = ReadDecimal(ohlc, "open");
            var high = ReadDecimal(ohlc, "high");
            var low = ReadDecimal(ohlc, "low");
            var prevClose = ReadDecimal(ohlc, "close", "prev_close", "previous_close");
            if (prevClose <= 0m) prevClose = ReadDecimal(payload, "prev_close", "close");
            if (prevClose <= 0m) prevClose = open > 0m ? open : ltp;
            if (open <= 0m) open = prevClose;
            if (high <= 0m) high = ltp;
            if (low <= 0m) low = ltp;

            var volume = ReadInt64(payload, "volume", "total_volume", "v");
            var chgPct = ReadDecimal(payload, "day_change_perc", "change_percent");
            if (chgPct == 0m && prevClose > 0m)
                chgPct = Math.Round(((ltp - prevClose) / prevClose) * 100m, 2);

            return new MarketQuoteSnapshot
            {
                Symbol = symbol.ToUpperInvariant(),
                Exchange = exchange,
                Ltp = Math.Round(ltp, 2),
                Open = Math.Round(open, 2),
                High = Math.Round(high, 2),
                Low = Math.Round(low, 2),
                PreviousClose = Math.Round(prevClose, 2),
                ChangePercent = Math.Round(chgPct, 2),
                Volume = volume,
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

    public static IReadOnlyList<MarketCandle> ParseCandlesJson(string json, string symbol, string timeframe, int count)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var payload = root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object ? p : root;
            if (!payload.TryGetProperty("candles", out var candlesEl) || candlesEl.ValueKind != JsonValueKind.Array)
                return Array.Empty<MarketCandle>();

            var list = new List<MarketCandle>();
            foreach (var row in candlesEl.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 5) continue;
                var rawTs = row[0].ValueKind == JsonValueKind.Number ? row[0].GetInt64() : 0L;
                if (rawTs <= 0) continue;

                var timestampUtc = rawTs > 9_999_999_999L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(rawTs).UtcDateTime
                    : DateTimeOffset.FromUnixTimeSeconds(rawTs).UtcDateTime;

                var o = ReadElementDecimal(row[1]);
                var h = ReadElementDecimal(row[2]);
                var l = ReadElementDecimal(row[3]);
                var c = ReadElementDecimal(row[4]);
                var v = row.GetArrayLength() >= 6 ? ReadElementInt64(row[5]) : 0L;
                if (c <= 0m) continue;

                list.Add(new MarketCandle
                {
                    Symbol = symbol.ToUpperInvariant(),
                    Timeframe = timeframe,
                    TimestampUtc = timestampUtc,
                    Open = Math.Round(o, 2),
                    High = Math.Round(h, 2),
                    Low = Math.Round(l, 2),
                    Close = Math.Round(c, 2),
                    Volume = v
                });
            }

            if (list.Count > count && count > 0)
            {
                return list.TakeLast(count).ToList();
            }

            return list;
        }
        catch
        {
            return Array.Empty<MarketCandle>();
        }
    }

    private static decimal ReadDecimal(JsonElement el, params string[] names)
    {
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var prop))
            {
                var d = ReadElementDecimal(prop);
                if (d != 0m) return d;
            }
        }
        return 0m;
    }

    private static long ReadInt64(JsonElement el, params string[] names)
    {
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var prop))
            {
                var v = ReadElementInt64(prop);
                if (v != 0L) return v;
            }
        }
        return 0L;
    }

    private static decimal ReadElementDecimal(JsonElement prop)
    {
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var d)) return d;
        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return 0m;
    }

    private static long ReadElementInt64(JsonElement prop)
    {
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var v)) return v;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var d)) return (long)d;
        if (prop.ValueKind == JsonValueKind.String &&
            long.TryParse(prop.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return 0L;
    }
}
