using System.Diagnostics;
using ATOS.Application.Configuration;
using ATOS.Application.Features.Trading;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.BackgroundServices;

/// <summary>
/// Supervises all 14 continuous market-hours background services independently.
/// Combines event-driven WebSocket / EventBus streaming with configurable hybrid polling intervals.
/// </summary>
public sealed class SupervisedServicesHost : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MonitoringOptions _monitoringOpts;
    private readonly MarketIntelligenceOptions _intelOpts;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILogger<SupervisedServicesHost> _logger;

    public static readonly string[] ServiceNames =
    {
        "Market Data Service",
        "WebSocket Listener",
        "Event Bus",
        "Market Scanner",
        "News Service",
        "Technical Analysis Service",
        "Volume Analysis Service",
        "Order Flow Service",
        "Pattern Discovery Service",
        "Historical Similarity Service",
        "Portfolio Manager",
        "Risk Manager",
        "Position Monitor",
        "Autonomous Execution Service",
        "Notification Service"
    };

    public SupervisedServicesHost(
        IServiceScopeFactory scopeFactory,
        IOptions<MonitoringOptions> monitoringOpts,
        IOptions<MarketIntelligenceOptions> intelOpts,
        IOptions<TradingDefaultsOptions> defaults,
        ILogger<SupervisedServicesHost> logger)
    {
        _scopeFactory = scopeFactory;
        _monitoringOpts = monitoringOpts.Value;
        _intelOpts = intelOpts.Value;
        _defaults = defaults.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _defaults.StartupDelaySeconds)), stoppingToken);
        var workerTasks = ServiceNames.Select(name => RunSupervisedWorkerAsync(name, stoppingToken)).ToList();
        await Task.WhenAll(workerTasks);
    }

    private async Task RunSupervisedWorkerAsync(string serviceName, CancellationToken stoppingToken)
    {
        int restarts = 0;
        var baseInterval = TimeSpan.FromSeconds(Math.Max(2, _monitoringOpts.PollIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await ExecuteServiceCycleAsync(serviceName, stoppingToken);
                sw.Stop();
                await UpdateHealthAsync(serviceName, "Running", sw.Elapsed.TotalMilliseconds, restarts, null, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                restarts++;
                _logger.LogError(ex, "Supervised service {ServiceName} failed (restart #{RestartCount}). Auto-restarting...", serviceName, restarts);
                await UpdateHealthAsync(serviceName, restarts <= _monitoringOpts.MaxWorkerRestartAttempts ? "Restarting" : "Failed",
                    sw.Elapsed.TotalMilliseconds, restarts, ex.Message, stoppingToken);

                if (restarts > _monitoringOpts.MaxWorkerRestartAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                    restarts = 0;
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _monitoringOpts.WorkerFailureBackoffSeconds)), stoppingToken);
                    continue;
                }
            }

            // Hybrid Monitoring Strategy: real-time/fast intervals for prices & risk; configured intervals for news/announcements/discovery
            var delay = serviceName switch
            {
                "Market Data Service" or "Position Monitor" or "Risk Manager" or "Event Bus" => baseInterval,
                "Autonomous Execution Service" => TimeSpan.FromSeconds(Math.Max(10, _monitoringOpts.AutoTradeScanIntervalSeconds)),
                "News Service" => TimeSpan.FromSeconds(Math.Max(10, _intelOpts.NewsPollIntervalSeconds)),
                "Pattern Discovery Service" => TimeSpan.FromSeconds(Math.Max(30, _intelOpts.CorporateAnnouncementsPollIntervalSeconds)),
                _ => TimeSpan.FromSeconds(Math.Max(10, _monitoringOpts.PollIntervalSeconds * 2))
            };
            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task ExecuteServiceCycleAsync(string serviceName, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAtosDbContext>();
        var collector = scope.ServiceProvider.GetRequiredService<IMarketDataCollector>();
        var riskEngine = scope.ServiceProvider.GetRequiredService<IRiskManagementEngine>();
        var portfolioEngine = scope.ServiceProvider.GetRequiredService<IPortfolioEngine>();
        var intelligence = scope.ServiceProvider.GetRequiredService<IMarketIntelligenceEngine>();
        var bus = scope.ServiceProvider.GetRequiredService<IMarketEventBus>();
        var events = scope.ServiceProvider.GetRequiredService<IEventStreamPublisher>();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var dailySchedule = scope.ServiceProvider.GetRequiredService<ATOS.Infrastructure.Services.DailyPaperScheduleService>();

        switch (serviceName)
        {
            case "Market Data Service":
                await collector.RefreshQuotesAsync(ct);
                break;

            case "Event Bus":
                _ = bus.PublishedEventsCount;
                break;

            case "News Service":
                await collector.RefreshNewsAsync(ct);
                break;

            case "Market Scanner":
                await intelligence.GetSnapshotAsync(ct);
                break;

            case "Pattern Discovery Service":
                await intelligence.RunPatternDiscoveryAsync(ct);
                break;

            case "Risk Manager":
                await riskEngine.CanTradeAsync(ct);
                break;

            case "Position Monitor":
                await MonitorOpenPositionsAsync(db, events, mediator, ct);
                break;

            case "Autonomous Execution Service":
                await dailySchedule.EvaluateAndApplyAsync(DateTime.UtcNow, ct);
                await RunAutonomousTradingCycleAsync(db, riskEngine, collector, events, mediator, ct);
                break;

            case "Portfolio Manager":
                await portfolioEngine.EvaluateRotationsAsync(ct);
                await CheckMarketCloseAsync(db, portfolioEngine, ct);
                break;

            default:
                await db.MarketQuotes.CountAsync(ct);
                break;
        }
    }

    private async Task MonitorOpenPositionsAsync(IAtosDbContext db, IEventStreamPublisher events, IMediator mediator, CancellationToken ct)
    {
        var openPositions = await db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
        if (openPositions.Count == 0) return;

        var quotes = await db.MarketQuotes.ToListAsync(ct);
        var trailDistFactor = 1m - (_defaults.TrailingStopDistancePercent / 100m);
        var activationFactor = 1m + (_defaults.TrailingStopActivationGainPercent / 100m);

        foreach (var pos in openPositions)
        {
            var q = quotes.FirstOrDefault(x => x.Symbol == pos.Symbol);
            if (q == null) continue;

            pos.CurrentPrice = q.Ltp;
            pos.UnrealizedPnl = pos.Side == TradeDirection.Buy
                ? Math.Round((q.Ltp - pos.AverageEntryPrice) * pos.Quantity, 2)
                : Math.Round((pos.AverageEntryPrice - q.Ltp) * pos.Quantity, 2);

            if (pos.Side == TradeDirection.Buy)
            {
                var candidateTrail = Math.Round(q.Ltp * trailDistFactor, 2);
                if (candidateTrail > pos.TrailingStop && q.Ltp > pos.AverageEntryPrice * activationFactor)
                {
                    pos.TrailingStop = candidateTrail;
                    await events.PublishAsync(EventCategory.Position, EventSeverity.Info, "PositionMonitor",
                        $"Trailing Stop Updated: {pos.Symbol}",
                        $"Trailing SL raised to INR {pos.TrailingStop:N2} (LTP: INR {q.Ltp:N2}).", pos.Symbol, ct: ct);
                }

                if (q.Ltp >= pos.TargetPrice)
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Target Hit"), ct);
                else if (q.Ltp <= pos.TrailingStop || q.Ltp <= pos.StopLoss)
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Stop Loss / Trailing Stop Hit"), ct);
            }
            else
            {
                if (q.Ltp <= pos.TargetPrice)
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Target Hit"), ct);
                else if (q.Ltp >= pos.TrailingStop || q.Ltp >= pos.StopLoss)
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Stop Loss / Trailing Stop Hit"), ct);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task RunAutonomousTradingCycleAsync(
        IAtosDbContext db,
        IRiskManagementEngine riskEngine,
        IMarketDataCollector collector,
        IEventStreamPublisher events,
        IMediator mediator,
        CancellationToken ct)
    {
        var settings = await db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings == null || !settings.AutoTradingEnabled || settings.KillSwitchActive)
            return;

        if (settings.PaperTradingMode && !settings.PaperTradingStarted)
            return;

        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        if (istNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            return;

        var startIst = TimeSpan.TryParse(settings.TradingStartIst, out var st) ? st : new TimeSpan(10, 0, 0);
        var endIst = TimeSpan.TryParse(settings.TradingEndIst, out var et) ? et : new TimeSpan(15, 0, 0);
        var timeOfDay = istNow.TimeOfDay;

        if (timeOfDay < startIst)
            return;

        // Auto square-off intraday positions before trading end window
        var bufferMins = Math.Max(1, _monitoringOpts.SquareOffBufferMinutesBeforeEnd);
        if (_monitoringOpts.AutoSquareOffIntradayBeforeClose && timeOfDay >= endIst.Subtract(TimeSpan.FromMinutes(bufferMins)))
        {
            var openPositions = await db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
            if (openPositions.Count > 0)
            {
                var quotes = await db.MarketQuotes.ToListAsync(ct);
                foreach (var pos in openPositions)
                {
                    var exitLtp = quotes.FirstOrDefault(q => q.Symbol == pos.Symbol)?.Ltp ?? pos.CurrentPrice;
                    await mediator.Send(new ClosePositionCommand(pos.Id, exitLtp, "Intraday EOD Auto Square-Off"), ct);
                }
            }
            return;
        }

        if (timeOfDay > endIst)
            return;

        var (canTrade, _, _) = await riskEngine.CanTradeAsync(ct);
        var openList = await db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
        var openSymbols = openList.Select(p => p.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!canTrade && openList.Count == 0)
            return;

        await collector.RefreshQuotesAsync(ct);
        var allQuotes = await db.MarketQuotes.ToListAsync(ct);

        var tracked = (string.IsNullOrWhiteSpace(settings.TrackedSymbolsCsv)
                ? _defaults.TrackedSymbolsCsv
                : settings.TrackedSymbolsCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        // Always evaluate open-position symbols first (for AI Reversal auto-sell), then top candidate symbols for auto-buy/sell entries
        var orderedSymbols = openSymbols
            .Concat(tracked.Where(s => !openSymbols.Contains(s))
                .OrderByDescending(s =>
                {
                    var q = allQuotes.FirstOrDefault(x => x.Symbol == s);
                    return q == null ? 0m : Math.Max(q.LatestAiScore, Math.Abs(q.ChangePercent) * 10m);
                }))
            .Distinct()
            .ToList();

        foreach (var sym in orderedSymbols)
        {
            if (ct.IsCancellationRequested) break;

            var isHeld = openSymbols.Contains(sym);
            var currentOpenCount = await db.Positions.CountAsync(p => p.IsOpen, ct);
            if (!isHeld && (!canTrade || currentOpenCount >= settings.MaxSimultaneousTrades))
                continue;

            try
            {
                await mediator.Send(new RunSymbolAnalysisCommand(sym, ExecuteIfApproved: true), ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Autonomous cycle failed for {Symbol}", sym);
            }
        }

        _ = events;
    }

    private async Task CheckMarketCloseAsync(IAtosDbContext db, IPortfolioEngine portfolioEngine, CancellationToken ct)
    {
        if (!_monitoringOpts.AutoRunMarketCloseProcessing) return;
        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        var closeTime = TimeSpan.TryParse(_defaults.MarketCloseIst, out var mc) ? mc : new TimeSpan(15, 30, 0);
        if (istNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || istNow.TimeOfDay < closeTime) return;

        var todayStr = istNow.ToString("yyyy-MM-dd");
        var alreadyGenerated = await db.MarketCloseReports.AnyAsync(r => r.TradingDate == todayStr, ct);
        if (!alreadyGenerated)
        {
            await portfolioEngine.RunMarketCloseProcessingAsync(ct);
        }
    }

    private async Task UpdateHealthAsync(string serviceName, string status, double durationMs, int restarts, string? error, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IAtosDbContext>();
            var entry = await db.BackgroundServiceHealths.FirstOrDefaultAsync(b => b.ServiceName == serviceName, ct);
            if (entry == null)
            {
                entry = new BackgroundServiceHealth { ServiceName = serviceName };
                db.BackgroundServiceHealths.Add(entry);
            }

            entry.Status = status;
            entry.LastHeartbeatUtc = DateTime.UtcNow;
            entry.LastCycleDurationMs = Math.Round(durationMs, 1);
            entry.CyclesCompleted += 1;
            entry.RestartCount = restarts;
            entry.LastError = error;
            entry.LastStatusMessage = error == null
                ? $"Cycle #{entry.CyclesCompleted} OK ({entry.LastCycleDurationMs}ms)"
                : $"Restarting (#{restarts}): {error}";
            await db.SaveChangesAsync(ct);
        }
        catch
        {
        }
    }
}
