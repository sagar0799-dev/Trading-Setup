using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.Persistence;
using ATOS.Infrastructure.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace ATOS.Tests;

public class DailyPaperScheduleTests : IClassFixture<TradingApiWebFactory>
{
    private readonly TradingApiWebFactory _factory;

    public DailyPaperScheduleTests(TradingApiWebFactory factory) => _factory = factory;

    [Fact]
    public async Task DailySchedule_RequiresCredentials_AndStarts10AmIst_Stops3PmIstOnMarketDays()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
        var shoonya = scope.ServiceProvider.GetRequiredService<IShoonyaClient>();
        var collector = scope.ServiceProvider.GetRequiredService<IMarketDataCollector>();
        var intelligence = scope.ServiceProvider.GetRequiredService<IMarketIntelligenceEngine>();
        var portfolio = scope.ServiceProvider.GetRequiredService<IPortfolioEngine>();
        var events = scope.ServiceProvider.GetRequiredService<IEventStreamPublisher>();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var paperOpts = scope.ServiceProvider.GetRequiredService<IOptions<PaperTradingOptions>>();
        var monitoringOpts = scope.ServiceProvider.GetRequiredService<IOptions<MonitoringOptions>>();
        var defaults = scope.ServiceProvider.GetRequiredService<IOptions<TradingDefaultsOptions>>();

        var svc = new DailyPaperScheduleService(db, shoonya, collector, intelligence, portfolio, events, mediator, paperOpts, monitoringOpts, defaults);

        var settings = await db.SystemSettings.FirstAsync();
        settings.PaperTradingMode = true;
        settings.PaperTradingStarted = false;
        settings.PaperTradingStartedAtUtc = null;
        settings.AutoTradingEnabled = false;
        settings.AutoDailyPaperSchedule = true;
        settings.LastAutoPaperSessionDateIst = null;
        settings.LastPreMarketPrepDateIst = null;
        settings.TradingStartIst = "10:00";
        settings.TradingEndIst = "15:00";
        settings.ShoonyaUserId = string.Empty;
        settings.ShoonyaPassword = string.Empty;
        settings.ShoonyaApiKey = string.Empty;
        settings.GrowwAccessToken = string.Empty;
        await db.SaveChangesAsync();

        // 2026-12-14 is Monday; 10:05 IST = 04:35 UTC
        var monday1005IstUtc = new DateTime(2026, 12, 14, 4, 35, 0, DateTimeKind.Utc);
        await svc.EvaluateAndApplyAsync(monday1005IstUtc);
        Assert.False(settings.PaperTradingStarted);
        Assert.False(settings.AutoTradingEnabled);

        // Save one-time Shoonya credentials
        settings.ShoonyaUserId = "FN241134";
        settings.ShoonyaPassword = "encrypted-or-secret";
        await db.SaveChangesAsync();

        // Saturday 2026-12-12 10:30 IST = 05:00 UTC -> must NOT start on weekend
        var saturday1030IstUtc = new DateTime(2026, 12, 12, 5, 0, 0, DateTimeKind.Utc);
        await svc.EvaluateAndApplyAsync(saturday1030IstUtc);
        Assert.False(settings.PaperTradingStarted);

        // Monday 09:50 IST = 04:20 UTC -> runs Pre-Market Prep (news/quotes/ranking), does NOT start trading before 10:00 AM IST
        var monday0950IstUtc = new DateTime(2026, 12, 14, 4, 20, 0, DateTimeKind.Utc);
        await svc.EvaluateAndApplyAsync(monday0950IstUtc);
        Assert.Equal("2026-12-14", settings.LastPreMarketPrepDateIst);
        Assert.False(settings.PaperTradingStarted);

        // Monday 10:05 IST -> MUST auto-start Paper Trading & connect Shoonya Paper Gateway
        await svc.EvaluateAndApplyAsync(monday1005IstUtc);
        Assert.True(settings.PaperTradingStarted);
        Assert.True(settings.AutoTradingEnabled);
        Assert.Equal("2026-12-14", settings.LastAutoPaperSessionDateIst);
        Assert.True(shoonya.IsConnected);

        // Simulate an open intraday paper position before 3:00 PM IST
        db.Positions.Add(new Position
        {
            Symbol = "RELIANCE",
            Exchange = "NSE",
            Side = TradeDirection.Buy,
            Quantity = 2,
            AverageEntryPrice = 1300m,
            CurrentPrice = 1312m,
            StopLoss = 1285m,
            TrailingStop = 1295m,
            TargetPrice = 1340m,
            IsOpen = true
        });
        await db.SaveChangesAsync();

        // Monday 15:00 IST = 09:30 UTC -> MUST square-off position, pause AutoTradingEnabled, and run daily AI learning report
        var monday1500IstUtc = new DateTime(2026, 12, 14, 9, 30, 0, DateTimeKind.Utc);
        await svc.EvaluateAndApplyAsync(monday1500IstUtc);

        Assert.False(settings.AutoTradingEnabled);
        Assert.True(settings.PaperTradingStarted);
        Assert.False(await db.Positions.AnyAsync(p => p.IsOpen));
        Assert.True(await db.MarketCloseReports.AnyAsync(r => r.TradingDate == "2026-12-14"));
    }
}
