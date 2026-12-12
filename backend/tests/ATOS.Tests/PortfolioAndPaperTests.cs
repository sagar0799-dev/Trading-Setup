using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ATOS.Tests;

public class PortfolioAndPaperTests
{
    [Fact]
    public async Task FreshInstall_StartsWithZeroFakeData_And_NotStartedPaperTrading()
    {
        using var factory = new TradingApiWebFactory();
        using var client = factory.CreateClient();

        var summary = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/paper-summary");
        Assert.False(summary.GetProperty("started").GetBoolean());
        Assert.Equal("Not Started", summary.GetProperty("status").GetString());
        Assert.Equal(0, summary.GetProperty("totalTrades").GetInt32());
        Assert.Equal(0m, summary.GetProperty("totalProfit").GetDecimal());
        Assert.Equal(0m, summary.GetProperty("totalLoss").GetDecimal());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("winRatePercent").ValueKind);

        var scanner = await client.GetFromJsonAsync<JsonElement>("/api/scanner");
        Assert.Equal(0, scanner.GetArrayLength());

        var ledger = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/ledger");
        Assert.Equal(0, ledger.GetArrayLength());

        var memories = await client.GetFromJsonAsync<JsonElement>("/api/intelligence/memory");
        Assert.Equal(0, memories.GetArrayLength());
    }

    [Fact]
    public async Task PaperTrading_Start_Execute_Close_RecordsRealLedgerAndDayOneMetrics()
    {
        using var factory = new TradingApiWebFactory();
        using var client = factory.CreateClient();

        var startResp = await client.PostAsync("/api/portfolio/paper-trading/start", null);
        Assert.Equal(HttpStatusCode.OK, startResp.StatusCode);
        var started = await startResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(started.GetProperty("started").GetBoolean());
        Assert.Equal(1, started.GetProperty("durationDays").GetInt32());

        var orderResp = await client.PostAsJsonAsync("/api/orders", new
        {
            symbol = "RELIANCE",
            direction = TradeDirection.Buy,
            entryPrice = 1280m,
            stopLoss = 1270m,
            targetPrice = 1310m,
            confidenceScore = 88m
        });
        Assert.Equal(HttpStatusCode.OK, orderResp.StatusCode);
        var order = await orderResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Filled", order.GetProperty("status").GetString());

        var livePos = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/live-positions");
        Assert.Equal(1, livePos.GetArrayLength());
        var posId = livePos[0].GetProperty("id").GetString();

        var closeResp = await client.PostAsJsonAsync($"/api/positions/{posId}/close", new { exitPrice = 1310m, reason = "Target Hit" });
        Assert.Equal(HttpStatusCode.OK, closeResp.StatusCode);

        var summary = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/paper-summary");
        Assert.Equal(1, summary.GetProperty("durationDays").GetInt32());
        Assert.Equal(1, summary.GetProperty("totalTrades").GetInt32());
        Assert.Equal(100.0m, summary.GetProperty("winRatePercent").GetDecimal());
        Assert.True(summary.GetProperty("totalProfit").GetDecimal() > 0m);

        var ledger = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/ledger?sector=Energy&outcome=PROFIT");
        Assert.Equal(1, ledger.GetArrayLength());
        Assert.True(ledger[0].GetProperty("brokerageAndTaxes").GetDecimal() > 0m);
    }

    [Fact]
    public async Task PortfolioAllocation_And_Intelligence_WorkWithRealStoredData()
    {
        using var factory = new TradingApiWebFactory();
        using var client = factory.CreateClient();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
            db.MarketQuotes.AddRange(
                new MarketQuoteSnapshot { Symbol = "RELIANCE", Ltp = 1295m, ChangePercent = 3.4m, Volume = 4000000, Vwap = 1288m, BidAskImbalance = 22m, Trend = "Bullish", LatestAiScore = 84m, LatestConfidence = 84m, LatestDecision = "BUY" },
                new MarketQuoteSnapshot { Symbol = "TCS", Ltp = 4185m, ChangePercent = 1.2m, Volume = 1400000, Vwap = 4170m, BidAskImbalance = 12m, Trend = "Bullish", LatestAiScore = 78m, LatestConfidence = 78m, LatestDecision = "BUY" },
                new MarketQuoteSnapshot { Symbol = "ICICIBANK", Ltp = 1288m, ChangePercent = 1.5m, Volume = 3200000, Vwap = 1282m, BidAskImbalance = 15m, Trend = "Bullish", LatestAiScore = 80m, LatestConfidence = 80m, LatestDecision = "BUY" }
            );
            db.MarketMemories.Add(new MarketMemoryRecord
            {
                Symbol = "RELIANCE", Sector = "Energy", Industry = "Oil & Gas", MoveCategory = "+3% Breakout",
                PriceMovePercent = 3.4m, Price = 1295m, Volume = 4000000, BuyerSellerRatio = 1.6m,
                Sentiment = "Positive", RootCauseExplanation = "Real test quote move", FinalOutcome = "Positive Continuation"
            });
            await db.SaveChangesAsync();
        }

        var plan = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/allocation");
        Assert.True(plan.GetProperty("cashReservePercent").GetDecimal() >= 15m);
        Assert.True(plan.GetProperty("diversificationScore").GetDecimal() > 0m);
        Assert.Equal(3, plan.GetProperty("allocations").GetArrayLength());

        var svcs = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/services");
        Assert.Equal(15, svcs.GetArrayLength());

        var snap = await client.GetFromJsonAsync<JsonElement>("/api/intelligence/snapshot");
        Assert.True(snap.GetProperty("sectorRotation").GetArrayLength() >= 3);

        await client.PostAsync("/api/intelligence/discover", null);
        var sim = await client.GetFromJsonAsync<JsonElement>("/api/intelligence/similar/RELIANCE");
        Assert.Equal(1, sim.GetProperty("foundMatchesCount").GetInt32());

        var closeResp = await client.PostAsync("/api/portfolio/market-close", null);
        Assert.Equal(HttpStatusCode.OK, closeResp.StatusCode);
    }
}
