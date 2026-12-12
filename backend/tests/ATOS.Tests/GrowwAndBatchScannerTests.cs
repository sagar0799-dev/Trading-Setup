using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.Persistence;
using ATOS.Infrastructure.Providers;
using ATOS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ATOS.Tests;

public class GrowwAndBatchScannerTests : IClassFixture<TradingApiWebFactory>
{
    private readonly TradingApiWebFactory _factory;
    private readonly HttpClient _client;

    public GrowwAndBatchScannerTests(TradingApiWebFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private sealed class CapturingExecutor : IResilientHttpExecutor
    {
        public string? LastUrl { get; private set; }
        public string? LastBody { get; private set; }
        public string? LastAuthHeader { get; private set; }
        public string? LastApiVersionHeader { get; private set; }
        private readonly string _responseJson;

        public CapturingExecutor(string responseJson) => _responseJson = responseJson;

        public async Task<ResilientHttpResult> SendAsync(
            string providerName,
            ProviderEndpointOptions options,
            Func<HttpRequestMessage> requestFactory,
            string? cacheKey = null,
            string? correlationId = null,
            CancellationToken ct = default)
        {
            using var req = requestFactory();
            LastUrl = req.RequestUri?.ToString();
            LastAuthHeader = req.Headers.Authorization?.ToString();
            LastApiVersionHeader = req.Headers.TryGetValues("X-API-VERSION", out var vals) ? string.Join(",", vals) : null;
            LastBody = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : null;
            return new ResilientHttpResult(true, 200, _responseJson, false, 8.5, null, correlationId ?? "test");
        }
    }

    private sealed class NoOpPublisher : IEventStreamPublisher
    {
        public Task<SystemEvent> PublishAsync(EventCategory category, EventSeverity severity, string source, string title, string message, string? symbol = null, object? payload = null, string? correlationId = null, CancellationToken ct = default) =>
            Task.FromResult(new SystemEvent());
        public Task BroadcastQuoteAsync(MarketQuoteSnapshot quote, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastAgentStateAsync(AgentState agent, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastDecisionAsync(TradeDecision decision, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastOrderAsync(TradeOrder order, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task GrowwDataProvider_ParsesLiveQuoteAndCandles_WithRequiredHeaders()
    {
        var quoteJson = """
        {
          "status": "SUCCESS",
          "payload": {
            "last_price": 2945.50,
            "volume": 4820190,
            "day_change_perc": 1.35,
            "ohlc": {
              "open": 2912.00,
              "high": 2955.00,
              "low": 2905.00,
              "close": 2906.25
            }
          }
        }
        """;

        var exec = new CapturingExecutor(quoteJson);
        var store = new GrowwSessionStore();
        store.SetSession("groww-secret-jwt-123", "Live", "CASH");

        var opts = Options.Create(new ProvidersOptions
        {
            Groww = new GrowwProviderOptions
            {
                Enabled = true,
                BaseUrl = "https://api.groww.in/v1",
                ApiVersion = "1.0",
                DefaultSegment = "CASH"
            }
        });

        var provider = new GrowwDataProvider(exec, store, opts, Options.Create(new TradingDefaultsOptions()));
        Assert.True(provider.IsEnabled);

        var quote = await provider.FetchQuoteAsync("RELIANCE", "NSE", "corr-1");
        Assert.NotNull(quote);
        Assert.Equal("RELIANCE", quote!.Symbol);
        Assert.Equal(2945.50m, quote.Ltp);
        Assert.Equal(2906.25m, quote.PreviousClose);
        Assert.Equal(1.35m, quote.ChangePercent);
        Assert.Equal(4820190, quote.Volume);
        Assert.Contains("/live-data/quote?exchange=NSE&segment=CASH&trading_symbol=RELIANCE", exec.LastUrl);
        Assert.Equal("Bearer groww-secret-jwt-123", exec.LastAuthHeader);
        Assert.Equal("1.0", exec.LastApiVersionHeader);

        var candlesJson = """
        {
          "status": "SUCCESS",
          "payload": {
            "candles": [
              [1764823800, 2910.0, 2925.0, 2905.0, 2920.5, 125000],
              [1764824100, 2920.5, 2948.0, 2918.0, 2945.5, 210000]
            ]
          }
        }
        """;
        var candlesExec = new CapturingExecutor(candlesJson);
        var candlesProvider = new GrowwDataProvider(candlesExec, store, opts, Options.Create(new TradingDefaultsOptions()));
        var candles = await candlesProvider.FetchCandlesAsync("RELIANCE", "5m", 50, "corr-2");
        Assert.Equal(2, candles.Count);
        Assert.Equal(2945.50m, candles[1].Close);
        Assert.Contains("/historical/candle/range", candlesExec.LastUrl);
        Assert.Contains("interval_in_minutes=5", candlesExec.LastUrl);
    }

    [Fact]
    public async Task GrowwBrokerClient_ConnectAndLiveOrder_SendsExpectedRestPayload()
    {
        var dbOpts = new DbContextOptionsBuilder<AtosDbContext>()
            .UseInMemoryDatabase($"groww_unit_{Guid.NewGuid():N}")
            .Options;
        await using var db = new AtosDbContext(dbOpts);
        db.SystemSettings.Add(new SystemSettings { ActiveBroker = "Shoonya" });
        db.DataSourceStates.Add(new DataSourceState { SourceName = "Groww API", Category = "Broker" });
        await db.SaveChangesAsync();

        var orderRespJson = """
        {
          "status": "SUCCESS",
          "payload": {
            "groww_order_id": "GMK123456789",
            "order_status": "OPEN"
          }
        }
        """;

        var exec = new CapturingExecutor(orderRespJson);
        var store = new GrowwSessionStore();
        var client = new GrowwBrokerClient(
            exec,
            db,
            new NoOpPublisher(),
            store,
            Options.Create(new ProvidersOptions
            {
                Groww = new GrowwProviderOptions
                {
                    Enabled = true,
                    BaseUrl = "https://api.groww.in/v1",
                    ApiVersion = "1.0",
                    DefaultSegment = "CASH",
                    DefaultProduct = "CNC"
                }
            }),
            Options.Create(new TradingDefaultsOptions()),
            NullLogger<GrowwBrokerClient>.Instance);

        var (ok, _) = await client.ConnectAsync("groww-live-token-999", "CASH");
        Assert.True(ok);
        Assert.True(client.IsConnected);

        var settings = await db.SystemSettings.FirstAsync();
        Assert.Equal("Groww", settings.ActiveBroker);

        var orderResult = await client.PlaceOrderAsync(new ShoonyaOrderRequest(
            "TCS", "NSE", TradeDirection.Buy, 5, "LIMIT", "CNC", 3850.00m, 3800.00m, 3950.00m, 81m, IsPaperTrade: false));

        Assert.True(orderResult.Success);
        Assert.Equal("GMK123456789", orderResult.BrokerOrderId);
        Assert.Contains("/order/create", exec.LastUrl);
        Assert.Equal("Bearer groww-live-token-999", exec.LastAuthHeader);
        Assert.Equal("1.0", exec.LastApiVersionHeader);
        Assert.Contains("\"trading_symbol\":\"TCS\"", exec.LastBody);
        Assert.Contains("\"transaction_type\":\"BUY\"", exec.LastBody);
        Assert.Contains("\"product\":\"CNC\"", exec.LastBody);
    }

    [Fact]
    public async Task SettingsMasking_AndBatchScanner_PopulateAiBuyAndSellPrices()
    {
        var statusResp = await _client.GetAsync("/api/broker/groww/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);

        var currentSettings = await _client.GetFromJsonAsync<JsonElement>("/api/settings");
        var settingsJson = currentSettings.GetRawText();
        var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(settingsJson)!;
        dict["activeBroker"] = "Groww";
        dict["growwSegment"] = "CASH";
        dict["growwAccessToken"] = "groww-secret-token-xyz987";

        var putResp = await _client.PutAsJsonAsync("/api/settings", dict);
        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
        var updated = await putResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Groww", updated.GetProperty("activeBroker").GetString());
        Assert.StartsWith("****", updated.GetProperty("growwAccessToken").GetString());

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
            var settings = await db.SystemSettings.FirstAsync();
            settings.TrackedSymbolsCsv = "RELIANCE";
            settings.ConfidenceThreshold = 60m;

            var rel = await db.MarketQuotes.FirstOrDefaultAsync(q => q.Symbol == "RELIANCE");
            if (rel == null)
            {
                rel = new MarketQuoteSnapshot { Symbol = "RELIANCE", Exchange = "NSE" };
                db.MarketQuotes.Add(rel);
            }
            rel.Ltp = 2900m;
            rel.Open = 2875m;
            rel.High = 2910m;
            rel.Low = 2870m;
            rel.PreviousClose = 2860m;
            rel.ChangePercent = 1.4m;
            rel.Volume = 3_500_000;
            rel.BidAskImbalance = 14m;
            rel.Vwap = 2890m;
            rel.Trend = "Bullish";
            rel.UpdatedAtUtc = DateTime.UtcNow;

            var baseTime = DateTime.UtcNow.AddHours(-2);
            for (var i = 0; i < 20; i++)
            {
                db.MarketCandles.Add(new MarketCandle
                {
                    Symbol = "RELIANCE",
                    Timeframe = "5m",
                    TimestampUtc = baseTime.AddMinutes(i * 5),
                    Open = 2860m + i * 2m,
                    High = 2864m + i * 2m,
                    Low = 2858m + i * 2m,
                    Close = 2862m + i * 2m,
                    Volume = 100_000 + i * 5000
                });
            }
            await db.SaveChangesAsync();
        }

        var batchResp = await _client.PostAsync("/api/scanner/analyze-all?execute=false", null);
        Assert.Equal(HttpStatusCode.OK, batchResp.StatusCode);

        var scanner = await _client.GetFromJsonAsync<List<JsonElement>>("/api/scanner");
        var reliance = scanner!.First(q => q.GetProperty("symbol").GetString() == "RELIANCE");
        Assert.True(reliance.GetProperty("suggestedEntry").GetDecimal() > 0m);
        Assert.True(reliance.GetProperty("suggestedStopLoss").GetDecimal() > 0m);
        Assert.True(reliance.GetProperty("suggestedTarget").GetDecimal() > 0m);
        Assert.True(reliance.GetProperty("suggestedQuantity").GetInt32() > 0);
    }
}
