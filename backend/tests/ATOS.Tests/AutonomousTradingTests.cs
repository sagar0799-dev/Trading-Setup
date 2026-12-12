using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATOS.Application.Features.Trading;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ATOS.Tests;

public class AutonomousTradingTests : IClassFixture<TradingApiWebFactory>
{
    private readonly TradingApiWebFactory _factory;
    private readonly HttpClient _client;

    public AutonomousTradingTests(TradingApiWebFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task ToggleAutoTrading_AndBrokerConnect_EnableAutonomousExecution()
    {
        var toggleResp = await _client.PostAsJsonAsync("/api/dashboard/auto-trading", new { enable = true });
        Assert.Equal(HttpStatusCode.OK, toggleResp.StatusCode);
        var toggleJson = await toggleResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(toggleJson.GetProperty("autoTradingEnabled").GetBoolean());
        Assert.True(toggleJson.GetProperty("paperTradingStarted").GetBoolean());

        var pauseResp = await _client.PostAsJsonAsync("/api/dashboard/auto-trading", new { enable = false });
        Assert.Equal(HttpStatusCode.OK, pauseResp.StatusCode);
        var pauseJson = await pauseResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(pauseJson.GetProperty("autoTradingEnabled").GetBoolean());

        var connectResp = await _client.PostAsJsonAsync("/api/broker/shoonya/connect", new
        {
            userId = "TEST_UID",
            forceLiveAuth = false,
            enableAutoTrading = true
        });
        Assert.Equal(HttpStatusCode.OK, connectResp.StatusCode);
        var connectJson = await connectResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(connectJson.GetProperty("success").GetBoolean());
        Assert.True(connectJson.GetProperty("autoTradingEnabled").GetBoolean());
    }

    [Fact]
    public async Task AutonomousAnalysis_AutoBuysOnStrongSignal_AndAutoSellsOnReversal()
    {
        await _client.PostAsJsonAsync("/api/dashboard/auto-trading", new { enable = true });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            var settings = await db.SystemSettings.FirstAsync();
            settings.ConfidenceThreshold = 60m;
            settings.AutoTradingEnabled = true;
            settings.PaperTradingMode = true;
            settings.PaperTradingStarted = true;
            settings.PaperTradingStartedAtUtc ??= DateTime.UtcNow;

            var oldOpen = await db.Positions.Where(p => p.IsOpen && p.Symbol == "INFY").ToListAsync();
            db.Positions.RemoveRange(oldOpen);

            var quote = await db.MarketQuotes.FirstOrDefaultAsync(q => q.Symbol == "INFY");
            if (quote == null)
            {
                quote = new MarketQuoteSnapshot { Symbol = "INFY", Exchange = "NSE" };
                db.MarketQuotes.Add(quote);
            }
            quote.Ltp = 1850m;
            quote.Open = 1810m;
            quote.High = 1855m;
            quote.Low = 1808m;
            quote.PreviousClose = 1800m;
            quote.ChangePercent = 2.78m;
            quote.Volume = 4_500_000;
            quote.Vwap = 1830m;
            quote.BidAskImbalance = 22m;
            quote.Trend = "Bullish";
            quote.UpdatedAtUtc = DateTime.UtcNow;

            var existingCandles = await db.MarketCandles.Where(c => c.Symbol == "INFY").ToListAsync();
            db.MarketCandles.RemoveRange(existingCandles);

            var t0 = DateTime.UtcNow.AddHours(-2);
            for (var i = 0; i < 20; i++)
            {
                db.MarketCandles.Add(new MarketCandle
                {
                    Symbol = "INFY",
                    Timeframe = "5m",
                    TimestampUtc = t0.AddMinutes(i * 5),
                    Open = 1800m + i * 2.4m,
                    High = 1804m + i * 2.4m,
                    Low = 1798m + i * 2.4m,
                    Close = 1803m + i * 2.4m,
                    Volume = 200_000 + i * 10_000
                });
            }
            await db.SaveChangesAsync();

            var buyDecision = await mediator.Send(new RunSymbolAnalysisCommand("INFY", ExecuteIfApproved: true, IsAutonomous: true));
            Assert.Equal(TradeDirection.Buy, buyDecision.Decision);

            var openPos = await db.Positions.FirstOrDefaultAsync(p => p.Symbol == "INFY" && p.IsOpen);
            Assert.NotNull(openPos);
            Assert.Equal(TradeDirection.Buy, openPos!.Side);

            // Flip quote and candles strongly bearish -> autonomous reversal must auto-sell/close open BUY position
            quote.Ltp = 1760m;
            quote.Open = 1850m;
            quote.High = 1852m;
            quote.Low = 1758m;
            quote.PreviousClose = 1840m;
            quote.ChangePercent = -4.35m;
            quote.Vwap = 1810m;
            quote.BidAskImbalance = -30m;
            quote.Trend = "Bearish";
            quote.UpdatedAtUtc = DateTime.UtcNow;

            var existingCandlesForFlip = await db.MarketCandles.Where(c => c.Symbol == "INFY").ToListAsync();
            db.MarketCandles.RemoveRange(existingCandlesForFlip);

            var latestT = DateTime.UtcNow.AddMinutes(-90);
            for (var i = 0; i < 15; i++)
            {
                db.MarketCandles.Add(new MarketCandle
                {
                    Symbol = "INFY",
                    Timeframe = "5m",
                    TimestampUtc = latestT.AddMinutes(i * 5),
                    Open = 1850m - i * 6m,
                    High = 1852m - i * 6m,
                    Low = 1844m - i * 6m,
                    Close = 1845m - i * 6m,
                    Volume = 600_000
                });
            }
            await db.SaveChangesAsync();

            var sellDecision = await mediator.Send(new RunSymbolAnalysisCommand("INFY", ExecuteIfApproved: true, IsAutonomous: true));
            Assert.Equal(TradeDirection.Sell, sellDecision.Decision);

            var stillOpen = await db.Positions.AnyAsync(p => p.Id == openPos.Id && p.IsOpen);
            Assert.False(stillOpen);

            var exitOrder = await db.TradeOrders
                .Where(o => o.Symbol == "INFY" && o.Direction == TradeDirection.Sell && o.Status == OrderStatus.Filled)
                .FirstOrDefaultAsync();
            Assert.NotNull(exitOrder);
        }
    }
}
