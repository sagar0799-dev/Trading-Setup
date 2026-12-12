using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ATOS.Tests;

public class TradingApiWebFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"atos_test_{Guid.NewGuid():N}.db";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Auth:Microsoft:Enabled", "false");
        builder.UseSetting("Providers:AiService:BaseUrl", "http://127.0.0.1:59999");
        builder.UseSetting("Providers:YahooFinance:Enabled", "false");
        builder.UseSetting("Providers:NseIndia:Enabled", "false");
        builder.ConfigureServices(services =>
        {
            var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AtosDbContext>));
            if (descriptor != null) services.Remove(descriptor);

            services.AddDbContext<AtosDbContext>(opts => opts.UseSqlite($"Data Source={_dbName}"));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { if (File.Exists(_dbName)) File.Delete(_dbName); } catch { }
    }
}

public class TradingApiIntegrationTests : IClassFixture<TradingApiWebFactory>
{
    private readonly TradingApiWebFactory _factory;
    private readonly HttpClient _client;

    public TradingApiIntegrationTests(TradingApiWebFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task HealthAndDashboardEndpoints_ReturnSuccessWithSeededData()
    {
        var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var dashResp = await _client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);

        var json = await dashResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("agents").GetArrayLength() >= 10);
        Assert.True(json.GetProperty("dataSources").GetArrayLength() >= 7);
    }

    [Fact]
    public async Task AnalyzeSymbol_ProducesDecisionAndLogsEventsForTimeTravel()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
            if (!db.MarketQuotes.Any(q => q.Symbol == "TCS"))
            {
                db.MarketQuotes.Add(new ATOS.Domain.Entities.MarketQuoteSnapshot
                {
                    Symbol = "TCS", Ltp = 4185m, Open = 4160m, High = 4195m, Low = 4150m,
                    PreviousClose = 4160m, ChangePercent = 0.60m, Volume = 1200000, Vwap = 4175m,
                    TotalBuyQuantity = 100000, TotalSellQuantity = 80000, BidAskImbalance = 11.1m, Trend = "Bullish"
                });
                await db.SaveChangesAsync();
            }
        }

        var analyzeResp = await _client.PostAsync("/api/scanner/analyze/TCS?execute=false", null);
        Assert.Equal(HttpStatusCode.OK, analyzeResp.StatusCode);

        var decision = await analyzeResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TCS", decision.GetProperty("symbol").GetString());
        Assert.Contains("Capital Preservation", decision.GetProperty("decisionHierarchyJson").GetString());
        Assert.Contains("Should I trade at all?", decision.GetProperty("traderChecklistJson").GetString());
        Assert.Contains("invalidation_conditions", decision.GetProperty("structuredRationaleJson").GetString());

        var replayResp = await _client.GetAsync("/api/time-travel");
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replay = await replayResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(replay.GetProperty("totalEvents").GetInt32() > 0);
    }

    [Fact]
    public async Task KillSwitch_PreventsOrderExecution()
    {
        await _client.PostAsync("/api/portfolio/paper-trading/start", null);
        var ksOn = await _client.PostAsJsonAsync("/api/dashboard/kill-switch", new { activate = true, reason = "Integration test" });
        Assert.Equal(HttpStatusCode.OK, ksOn.StatusCode);

        var orderResp = await _client.PostAsJsonAsync("/api/orders", new
        {
            symbol = "RELIANCE",
            direction = TradeDirection.Buy,
            entryPrice = 1300m,
            stopLoss = 1290m,
            targetPrice = 1330m,
            confidenceScore = 95m
        });
        Assert.Equal(HttpStatusCode.OK, orderResp.StatusCode);
        var order = await orderResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Rejected", order.GetProperty("status").GetString());
        Assert.Contains("KILL SWITCH", order.GetProperty("rejectionReason").GetString());

        await _client.PostAsJsonAsync("/api/dashboard/kill-switch", new { activate = false, reason = "Reset" });
    }

    [Fact]
    public async Task SettingsEndpoint_MasksApiSecretsOnRead()
    {
        var current = await _client.GetFromJsonAsync<JsonElement>("/api/settings");
        var updatedPayload = new
        {
            totalCapital = 1000000m,
            maxDailyLossPercent = 1.0m,
            minDailyTargetPercent = 3.0m,
            maxDailyTargetPercent = 4.0m,
            maxRiskPerTradePercent = 0.5m,
            minRiskRewardRatio = 1.8m,
            maxSimultaneousTrades = 3,
            confidenceThreshold = 72.0m,
            paperTradingMode = true,
            autoTradingEnabled = false,
            tradingStartIst = "09:15",
            tradingEndIst = "15:15",
            activeStrategy = "AdaptiveMultiFactor",
            llmProvider = "BuiltInQuantLLM",
            llmModel = "gemini-2.5-flash",
            shoonyaUserId = "USER1",
            shoonyaVendorCode = "VC1",
            shoonyaApiKey = "SECRET-SHOONYA-KEY-9988",
            newsApiKey = "NEWS-SECRET-1234",
            gNewsApiKey = "",
            notificationWebhookUrl = "",
            trackedSymbolsCsv = "RELIANCE,TCS"
        };

        var putResp = await _client.PutAsJsonAsync("/api/settings", updatedPayload);
        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
        var sanitized = await putResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("****9988", sanitized.GetProperty("shoonyaApiKey").GetString());
        Assert.Equal("****1234", sanitized.GetProperty("newsApiKey").GetString());
        Assert.True(current.TryGetProperty("totalCapital", out _));
    }
}
