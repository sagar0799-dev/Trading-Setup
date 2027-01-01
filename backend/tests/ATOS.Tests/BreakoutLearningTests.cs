using ATOS.Application.Configuration;
using ATOS.Application.Features.Trading;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.Persistence;
using ATOS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace ATOS.Tests;

public class BreakoutLearningTests : IClassFixture<TradingApiWebFactory>
{
    private readonly TradingApiWebFactory _factory;

    public BreakoutLearningTests(TradingApiWebFactory factory) => _factory = factory;

    [Fact]
    public async Task BreakoutLearner_ExtractsCompressionAndRvolPatterns_AndAppliesToBuyScoring()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
        var events = scope.ServiceProvider.GetRequiredService<IEventStreamPublisher>();
        var intelOpts = scope.ServiceProvider.GetRequiredService<IOptions<MarketIntelligenceOptions>>();
        var portOpts = scope.ServiceProvider.GetRequiredService<IOptions<PortfolioOptions>>();
        var defaults = scope.ServiceProvider.GetRequiredService<IOptions<TradingDefaultsOptions>>();
        var mediator = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();

        // 1. Seed real daily bars reproducing ARROWGREEN's Dec 2026 compression -> RVOL breakout profile
        var sym = $"TESTBRK{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var baseUtc = DateTime.UtcNow.AddDays(-12);
        var vols = new long[] { 150_000, 140_000, 130_000, 20_000, 15_000, 18_000, 12_000, 16_000, 2_200_000, 650_000 };
        var closes = new decimal[] { 680m, 682m, 681m, 678m, 675m, 679m, 682m, 687m, 775m, 792m };

        for (var i = 0; i < vols.Length; i++)
        {
            var prev = i == 0 ? 680m : closes[i - 1];
            db.MarketCandles.Add(new MarketCandle
            {
                Symbol = sym,
                Timeframe = "1d",
                TimestampUtc = baseUtc.AddDays(i),
                Open = prev,
                High = Math.Max(prev, closes[i]) + 4m,
                Low = Math.Min(prev, closes[i]) - 2m,
                Close = closes[i],
                Volume = vols[i]
            });
        }
        await db.SaveChangesAsync();

        var intel = new MarketIntelligenceEngine(db, events, intelOpts, portOpts, defaults);
        var report = await intel.LearnFromSymbolBreakoutsAsync(sym, "Patent Grant + Institutional Bulk Deal");

        Assert.True(report.SurgesLearnedCount >= 1, report.Summary);
        Assert.Contains(report.LearnedEvents, e => e.MoveCategory == "Post-Compression Volume Breakout");
        Assert.Contains(report.LearnedEvents, e => e.FinalOutcome.Contains("Win: T+1 Follow-Through"));
        Assert.Contains(report.TopPatterns, p => p.PatternName.Contains("Post-Compression Volume Breakout") && p.Validated);

        // 2. Now test applying learned pattern to an EARLY breakout candidate (+4.2%, 4x RVOL, above VWAP)
        var candidate = $"BUYBRK{Guid.NewGuid():N}"[..11].ToUpperInvariant();
        db.MarketQuotes.Add(new MarketQuoteSnapshot
        {
            Symbol = candidate,
            Exchange = "NSE",
            Ltp = 720m,
            Open = 695m,
            High = 724m,
            Low = 692m,
            PreviousClose = 691m,
            ChangePercent = 4.20m,
            Volume = 850_000,
            Vwap = 708m,
            BidAskImbalance = 16m,
            Trend = "Bullish"
        });

        var base5m = DateTime.UtcNow.AddHours(-2);
        for (var i = 0; i < 15; i++)
        {
            var barVol = i == 14 ? 320_000L : (i >= 10 ? 22_000L : 85_000L);
            db.MarketCandles.Add(new MarketCandle
            {
                Symbol = candidate,
                Timeframe = "5m",
                TimestampUtc = base5m.AddMinutes(i * 5),
                Open = 690m + i * 2m,
                High = 693m + i * 2m,
                Low = 689m + i * 2m,
                Close = 692m + i * 2m,
                Volume = barVol
            });
        }
        var settings = await db.SystemSettings.FirstAsync();
        settings.ConfidenceThreshold = 74m;
        await db.SaveChangesAsync();

        var buyDecision = await mediator.Send(new RunSymbolAnalysisCommand(candidate, ExecuteIfApproved: false, IsAutonomous: false));
        Assert.Equal(TradeDirection.Buy, buyDecision.Decision);
        Assert.True(buyDecision.FinalScore >= 74m, $"Expected strong breakout score >= 74%, actual={buyDecision.FinalScore}%");
        Assert.Contains("Post-Compression Volume Breakout", buyDecision.PatternMatchSummary);
        Assert.Contains("EARLY BREAKOUT IGNITION", buyDecision.PatternMatchSummary);

        // 3. Test Overextension Chase Guard when stock is already +13.9% intraday
        var q = await db.MarketQuotes.FirstAsync(x => x.Symbol == candidate);
        q.Ltp = 787m;
        q.ChangePercent = 13.89m;
        await db.SaveChangesAsync();

        var chaseDecision = await mediator.Send(new RunSymbolAnalysisCommand(candidate, ExecuteIfApproved: false, IsAutonomous: false));
        Assert.Equal(TradeDirection.NoTrade, chaseDecision.Decision);
        Assert.Contains("CHASE GUARD", chaseDecision.PatternMatchSummary);
    }

    [Fact]
    public async Task DailyWinnerAnalyzer_RanksTopGainers_ExtractsConditions_AndCreatesConditionPatterns()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
        var events = scope.ServiceProvider.GetRequiredService<IEventStreamPublisher>();
        var intelOpts = scope.ServiceProvider.GetRequiredService<IOptions<MarketIntelligenceOptions>>();
        var portOpts = scope.ServiceProvider.GetRequiredService<IOptions<PortfolioOptions>>();
        var defaults = scope.ServiceProvider.GetRequiredService<IOptions<TradingDefaultsOptions>>();

        var sym = $"WINTOP{Guid.NewGuid():N}"[..11].ToUpperInvariant();
        var vols = new long[] { 120_000, 110_000, 100_000, 18_000, 15_000, 14_000, 16_000, 12_000, 2_100_000 };
        var closes = new decimal[] { 500m, 502m, 501m, 499m, 500m, 501m, 503m, 505m, 575m };
        var baseUtc = DateTime.UtcNow.AddDays(-(vols.Length - 1));

        for (var i = 0; i < vols.Length; i++)
        {
            var prev = i == 0 ? 500m : closes[i - 1];
            db.MarketCandles.Add(new MarketCandle
            {
                Symbol = sym,
                Timeframe = "1d",
                TimestampUtc = baseUtc.AddDays(i),
                Open = prev,
                High = Math.Max(prev, closes[i]) + 3m,
                Low = Math.Min(prev, closes[i]) - 2m,
                Close = closes[i],
                Volume = vols[i]
            });
        }

        db.MarketQuotes.Add(new MarketQuoteSnapshot
        {
            Symbol = sym,
            Exchange = "NSE",
            Ltp = 575m,
            Open = 520m,
            High = 578m,
            Low = 518m,
            PreviousClose = 505m,
            ChangePercent = 13.86m,
            Volume = 2_100_000,
            Vwap = 557m,
            Trend = "Bullish"
        });
        await db.SaveChangesAsync();

        var intel = new MarketIntelligenceEngine(db, events, intelOpts, portOpts, defaults);
        var report = await intel.AnalyzeDailyTopGainersAsync();

        Assert.NotEmpty(report.Winners);
        var winner = report.Winners.First(w => w.Symbol == sym);
        Assert.Contains("High-RVOL", winner.WinningConditionsCsv);
        Assert.Contains("Pre-Move Volume Compression", winner.WinningConditionsCsv);
        Assert.Contains("20D Range Breakout", winner.WinningConditionsCsv);
        Assert.True(winner.HeldAboveEma20);
        Assert.NotEmpty(report.TopConditions);

        var conditionPatterns = await db.DiscoveredPatterns
            .Where(p => p.PatternName.StartsWith("Daily Winner Condition:"))
            .ToListAsync();
        Assert.NotEmpty(conditionPatterns);
    }

    [Fact]
    public async Task SidewaysChop_AndSameSymbolCooldown_PreventOvertradingLosses()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
        var mediator = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();

        var sym = $"CHOP{Guid.NewGuid():N}"[..10].ToUpperInvariant();
        db.MarketQuotes.Add(new MarketQuoteSnapshot
        {
            Symbol = sym,
            Exchange = "NSE",
            Ltp = 1400m,
            Open = 1399m,
            High = 1405m,
            Low = 1392m,
            PreviousClose = 1399.50m,
            ChangePercent = 0.04m,
            Volume = 800_000,
            Vwap = 1399m,
            BidAskImbalance = 0m,
            Trend = "Sideways"
        });

        var t0 = DateTime.UtcNow.AddHours(-2);
        for (var i = 0; i < 16; i++)
        {
            var price = 1400m + (i % 2 == 0 ? 1m : -1m);
            db.MarketCandles.Add(new MarketCandle
            {
                Symbol = sym,
                Timeframe = "5m",
                TimestampUtc = t0.AddMinutes(i * 5),
                Open = price,
                High = price + 2m,
                Low = price - 2m,
                Close = price,
                Volume = 100_000
            });
        }

        var settings = await db.SystemSettings.FirstAsync();
        settings.ConfidenceThreshold = 60m;
        settings.AutoTradingEnabled = true;
        settings.PaperTradingMode = true;
        settings.PaperTradingStarted = true;
        settings.PaperTradingStartedAtUtc ??= DateTime.UtcNow;
        await db.SaveChangesAsync();

        // 1. Flat sideways chop with RVOL=1.0x and no real move must return NO TRADE even at 60% threshold
        var chopDecision = await mediator.Send(new RunSymbolAnalysisCommand(sym, ExecuteIfApproved: true, IsAutonomous: true));
        Assert.Equal(TradeDirection.NoTrade, chopDecision.Decision);

        // 2. Strong trend setup right after a closed trade on the same symbol must be blocked by SameSymbolCooldownMinutes
        var coolSym = $"COOL{Guid.NewGuid():N}"[..10].ToUpperInvariant();
        db.TradeLedgers.Add(new TradeLedgerEntry
        {
            TradeCode = $"TRD-{Guid.NewGuid():N}"[..10],
            Symbol = coolSym,
            Direction = "BUY",
            Quantity = 10,
            EntryPrice = 1000m,
            ExitPrice = 990m,
            NetPnl = -105m,
            BuyTimeUtc = DateTime.UtcNow.AddMinutes(-10),
            SellTimeUtc = DateTime.UtcNow.AddMinutes(-2),
            ExitReason = "Stop Loss / Trailing Stop Hit",
            IsPaperTrade = true
        });
        db.MarketQuotes.Add(new MarketQuoteSnapshot
        {
            Symbol = coolSym,
            Exchange = "NSE",
            Ltp = 1030m,
            Open = 1000m,
            High = 1032m,
            Low = 998m,
            PreviousClose = 1000m,
            ChangePercent = 3.0m,
            Volume = 2_000_000,
            Vwap = 1015m,
            BidAskImbalance = 20m,
            Trend = "Bullish"
        });
        for (var i = 0; i < 15; i++)
        {
            db.MarketCandles.Add(new MarketCandle
            {
                Symbol = coolSym,
                Timeframe = "5m",
                TimestampUtc = t0.AddMinutes(i * 5),
                Open = 1000m + i * 2m,
                High = 1003m + i * 2m,
                Low = 999m + i * 2m,
                Close = 1002m + i * 2m,
                Volume = i == 14 ? 400_000L : 80_000L
            });
        }
        await db.SaveChangesAsync();

        await mediator.Send(new RunSymbolAnalysisCommand(coolSym, ExecuteIfApproved: true, IsAutonomous: true));
        var opened = await db.Positions.AnyAsync(p => p.Symbol == coolSym && p.IsOpen);
        Assert.False(opened);
    }

    [Fact]
    public async Task OverboughtLowRvolSetup_DoesNotInheritUnmatchedBreakoutPattern_ReturnsNoTrade()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
        var mediator = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();

        // Seed a validated 100% WR breakout pattern in DB to ensure non-breakout setups don't falsely inherit it
        if (!await db.DiscoveredPatterns.AnyAsync(p => p.Validated))
        {
            db.DiscoveredPatterns.Add(new DiscoveredPattern
            {
                PatternName = "Strategy: Post-Compression Volume Breakout",
                Description = "Test validated pattern",
                WinRatePercent = 100m,
                ConfidenceScore = 90m,
                OccurrencesCount = 11,
                Validated = true
            });
        }

        var settings = await db.SystemSettings.FirstAsync();
        settings.ConfidenceThreshold = 74m;

        var sym = $"EXH{Guid.NewGuid():N}"[..10].ToUpperInvariant();
        db.MarketQuotes.Add(new MarketQuoteSnapshot
        {
            Symbol = sym,
            Exchange = "NSE",
            Ltp = 1424m,
            Open = 1393.8m,
            High = 1426m,
            Low = 1392m,
            PreviousClose = 1401.7m,
            ChangePercent = 1.47m,
            Volume = 400_000,
            Vwap = 1412.5m,
            Trend = "Bullish"
        });

        // Realistic intraday climb (~60% up bars, RSI > 76) on weak ~1.1x RVOL without genuine RVOL breakout
        var t0 = DateTime.UtcNow.AddHours(-2);
        decimal price = 1396m;
        for (var i = 0; i < 16; i++)
        {
            var step = (i % 3 == 1 && i < 12) ? -0.4m : 2.3m;
            var open = price;
            price += step;
            db.MarketCandles.Add(new MarketCandle
            {
                Symbol = sym,
                Timeframe = "5m",
                TimestampUtc = t0.AddMinutes(i * 5),
                Open = open,
                High = Math.Max(open, price) + 1.0m,
                Low = Math.Min(open, price) - 1.0m,
                Close = price,
                Volume = i == 15 ? 110_000L : 100_000L
            });
        }
        await db.SaveChangesAsync();

        var decision = await mediator.Send(new RunSymbolAnalysisCommand(sym, ExecuteIfApproved: false));
        Assert.Equal(TradeDirection.NoTrade, decision.Decision);
        Assert.DoesNotContain("Post-Compression Volume Breakout", decision.PatternMatchSummary);
    }
}
