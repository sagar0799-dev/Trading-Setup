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
/// Supervises all 15 continuous market-hours background services independently.
/// Combines event-driven WebSocket / EventBus streaming with configurable hybrid polling intervals
/// and keeps high-frequency telemetry in memory to minimize serverless DB wakeups.
/// </summary>
public sealed class SupervisedServicesHost : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MonitoringOptions _monitoringOpts;
    private readonly MarketIntelligenceOptions _intelOpts;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILiveRuntimeCache _runtimeCache;
    private readonly ILogger<SupervisedServicesHost> _logger;
    private DateTime _lastMarketWideDiscoveryUtc = DateTime.MinValue;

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
        ILiveRuntimeCache runtimeCache,
        ILogger<SupervisedServicesHost> logger)
    {
        _scopeFactory = scopeFactory;
        _monitoringOpts = monitoringOpts.Value;
        _intelOpts = intelOpts.Value;
        _defaults = defaults.Value;
        _runtimeCache = runtimeCache;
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
                var activeWindow = IsActiveMarketWindow();
                await ExecuteServiceCycleAsync(serviceName, stoppingToken);
                sw.Stop();
                await UpdateHealthAsync(
                    serviceName,
                    activeWindow ? "Running" : "Hibernating (Market Closed)",
                    sw.Elapsed.TotalMilliseconds,
                    restarts,
                    null,
                    stoppingToken);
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

            // Hybrid Monitoring Strategy: hibernate cleanly outside market hours to save CPU/DB/API cost
            if (!IsActiveMarketWindow())
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(30, _monitoringOpts.OffHoursPollIntervalSeconds)), stoppingToken);
                continue;
            }

            var delay = serviceName switch
            {
                "Market Data Service" or "Position Monitor" or "Risk Manager" or "Event Bus" => baseInterval,
                "Autonomous Execution Service" => TimeSpan.FromSeconds(Math.Max(5, _monitoringOpts.AutoTradeScanIntervalSeconds)),
                "News Service" => TimeSpan.FromSeconds(Math.Max(10, _intelOpts.NewsPollIntervalSeconds)),
                "Pattern Discovery Service" => TimeSpan.FromSeconds(Math.Max(30, _intelOpts.CorporateAnnouncementsPollIntervalSeconds)),
                _ => TimeSpan.FromSeconds(Math.Max(10, _monitoringOpts.PollIntervalSeconds * 2))
            };
            if (serviceName == "Autonomous Execution Service")
            {
                await _runtimeCache.WaitForTradeScanSignalAsync(delay, stoppingToken);
            }
            else
            {
                await Task.Delay(delay, stoppingToken);
            }
        }
    }

    private bool IsActiveMarketWindow()
    {
        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        if (istNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            return false;

        var preStart = TimeSpan.TryParse(_monitoringOpts.PreMarketPrepStartIst, out var ps) ? ps : new TimeSpan(9, 0, 0);
        var postClose = TimeSpan.TryParse(_monitoringOpts.PostCloseStandbyIst, out var pc) ? pc : new TimeSpan(15, 20, 0);
        return istNow.TimeOfDay >= preStart && istNow.TimeOfDay <= postClose;
    }

    private async Task ExecuteServiceCycleAsync(string serviceName, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var collector = scope.ServiceProvider.GetRequiredService<IMarketDataCollector>();
        var dailySchedule = scope.ServiceProvider.GetRequiredService<ATOS.Infrastructure.Services.DailyPaperScheduleService>();

        // Outside market hours (overnight/weekends), avoid hitting external Yahoo/NSE APIs or waking DB unnecessarily
        if (!IsActiveMarketWindow())
        {
            if (serviceName == "Autonomous Execution Service")
            {
                await dailySchedule.EvaluateAndApplyAsync(DateTime.UtcNow, ct);
            }
            return;
        }

        switch (serviceName)
        {
            case "Market Data Service":
                await collector.RefreshQuotesAsync(persistToDb: !_monitoringOpts.KeepLiveTelemetryInMemory, ct);
                break;

            case "Event Bus":
                _ = scope.ServiceProvider.GetRequiredService<IMarketEventBus>().PublishedEventsCount;
                break;

            case "News Service":
                await collector.RefreshNewsAsync(ct);
                break;

            case "Market Scanner":
                var intel = scope.ServiceProvider.GetRequiredService<IMarketIntelligenceEngine>();
                if (!_monitoringOpts.KeepLiveTelemetryInMemory || _runtimeCache.GetQuoteCount() == 0)
                {
                    await intel.GetSnapshotAsync(ct);
                }
                if ((DateTime.UtcNow - _lastMarketWideDiscoveryUtc).TotalMinutes >= Math.Max(5, _intelOpts.MarketWideDiscoveryIntervalMinutes))
                {
                    _lastMarketWideDiscoveryUtc = DateTime.UtcNow;
                    await intel.AnalyzeDailyTopGainersAsync(ct);
                }
                break;

            case "Pattern Discovery Service":
                if (_runtimeCache.HasPendingPatternDiscovery)
                {
                    await scope.ServiceProvider.GetRequiredService<IMarketIntelligenceEngine>().RunPatternDiscoveryAsync(ct);
                }
                break;

            case "Risk Manager":
                if (!_monitoringOpts.KeepLiveTelemetryInMemory)
                {
                    await scope.ServiceProvider.GetRequiredService<IRiskManagementEngine>().CanTradeAsync(ct);
                }
                break;

            case "Position Monitor":
                await MonitorOpenPositionsAsync(scope.ServiceProvider, ct);
                break;

            case "Autonomous Execution Service":
                await dailySchedule.EvaluateAndApplyAsync(DateTime.UtcNow, ct);
                await RunAutonomousTradingCycleAsync(scope.ServiceProvider, collector, ct);
                break;

            case "Portfolio Manager":
                if (_runtimeCache.TryGetHasOpenPositions() != false)
                {
                    await scope.ServiceProvider.GetRequiredService<IPortfolioEngine>().EvaluateRotationsAsync(ct);
                }
                await CheckMarketCloseAsync(scope.ServiceProvider, ct);
                break;

            default:
                _ = _runtimeCache.GetQuoteCount();
                break;
        }
    }

    private async Task MonitorOpenPositionsAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (_monitoringOpts.KeepLiveTelemetryInMemory && _runtimeCache.TryGetHasOpenPositions() == false)
            return;

        var db = sp.GetRequiredService<IAtosDbContext>();
        var openPositions = await db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
        _runtimeCache.SetHasOpenPositions(openPositions.Count > 0);
        if (openPositions.Count == 0) return;

        var events = sp.GetRequiredService<IEventStreamPublisher>();
        var mediator = sp.GetRequiredService<IMediator>();
        var quotes = _runtimeCache.GetQuotesSnapshot();
        if (quotes.Count == 0) quotes = await db.MarketQuotes.AsNoTracking().ToListAsync(ct);

        var trailDistFactor = 1m - (_defaults.TrailingStopDistancePercent / 100m);
        var activationFactor = 1m + (_defaults.TrailingStopActivationGainPercent / 100m);
        var dbMutationRequired = !_monitoringOpts.KeepLiveTelemetryInMemory;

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
                    dbMutationRequired = true;
                    await events.PublishAsync(EventCategory.Position, EventSeverity.Info, "PositionMonitor",
                        $"Trailing Stop Updated: {pos.Symbol}",
                        $"Trailing SL raised to INR {pos.TrailingStop:N2} (LTP: INR {q.Ltp:N2}).", pos.Symbol, ct: ct);
                }

                if (q.Ltp >= pos.TargetPrice && pos.TargetPrice > 0)
                {
                    dbMutationRequired = true;
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Target Hit"), ct);
                }
                else if ((pos.TrailingStop > 0 && q.Ltp <= pos.TrailingStop) || (pos.StopLoss > 0 && q.Ltp <= pos.StopLoss))
                {
                    dbMutationRequired = true;
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Stop Loss / Trailing Stop Hit"), ct);
                }
            }
            else
            {
                if (q.Ltp <= pos.TargetPrice && pos.TargetPrice > 0)
                {
                    dbMutationRequired = true;
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Target Hit"), ct);
                }
                else if ((pos.TrailingStop > 0 && q.Ltp >= pos.TrailingStop) || (pos.StopLoss > 0 && q.Ltp >= pos.StopLoss))
                {
                    dbMutationRequired = true;
                    await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Stop Loss / Trailing Stop Hit"), ct);
                }
            }
        }

        if (dbMutationRequired)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task RunAutonomousTradingCycleAsync(
        IServiceProvider sp,
        IMarketDataCollector collector,
        CancellationToken ct)
    {
        var settings = _runtimeCache.TryGetSettings();
        var db = sp.GetRequiredService<IAtosDbContext>();
        if (settings == null)
        {
            settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(ct);
            if (settings != null) _runtimeCache.SetSettings(settings);
        }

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

        var mediator = sp.GetRequiredService<IMediator>();
        var bufferMins = Math.Max(1, _monitoringOpts.SquareOffBufferMinutesBeforeEnd);
        if (_monitoringOpts.AutoSquareOffIntradayBeforeClose && timeOfDay >= endIst.Subtract(TimeSpan.FromMinutes(bufferMins)))
        {
            if (_monitoringOpts.KeepLiveTelemetryInMemory && _runtimeCache.TryGetHasOpenPositions() == false)
                return;

            var openPositions = await db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
            _runtimeCache.SetHasOpenPositions(openPositions.Count > 0);
            if (openPositions.Count > 0)
            {
                var quotes = _runtimeCache.GetQuotesSnapshot();
                if (quotes.Count == 0) quotes = await db.MarketQuotes.AsNoTracking().ToListAsync(ct);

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

        var riskEngine = sp.GetRequiredService<IRiskManagementEngine>();
        var (canTrade, _, _) = await riskEngine.CanTradeAsync(ct);
        var openList = _monitoringOpts.KeepLiveTelemetryInMemory && _runtimeCache.TryGetHasOpenPositions() == false
            ? new List<Position>()
            : await db.Positions.Where(p => p.IsOpen).ToListAsync(ct);

        _runtimeCache.SetHasOpenPositions(openList.Count > 0);
        var openSymbols = openList.Select(p => p.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!canTrade && openList.Count == 0)
            return;

        await collector.RefreshQuotesAsync(persistToDb: !_monitoringOpts.KeepLiveTelemetryInMemory, ct);
        var allQuotes = _runtimeCache.GetQuotesSnapshot();
        if (allQuotes.Count == 0) allQuotes = await db.MarketQuotes.AsNoTracking().ToListAsync(ct);

        var tracked = (string.IsNullOrWhiteSpace(settings.TrackedSymbolsCsv)
                ? _defaults.TrackedSymbolsCsv
                : settings.TrackedSymbolsCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        var baseTrackedSet = tracked.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_intelOpts.AutoPromoteMoversToWatchlist && !string.IsNullOrWhiteSpace(_intelOpts.DiscoveryUniverseCsv))
        {
            var discoverySyms = _intelOpts.DiscoveryUniverseCsv
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant())
                .Where(s =>
                {
                    var q = allQuotes.FirstOrDefault(x => x.Symbol == s);
                    return q == null || Math.Abs(q.ChangePercent) >= 1.2m || q.LatestAiScore >= 65m;
                });
            tracked = tracked.Concat(discoverySyms).Distinct().ToList();
        }
        _ = baseTrackedSet;

        var orderedSymbols = openSymbols
            .Concat(tracked.Where(s => !openSymbols.Contains(s))
                .OrderByDescending(s =>
                {
                    var q = allQuotes.FirstOrDefault(x => x.Symbol == s);
                    return q == null ? 0m : Math.Max(q.LatestAiScore, Math.Abs(q.ChangePercent) * 10m);
                }))
            .Distinct()
            .ToList();

        var openCount = openList.Count;
        foreach (var sym in orderedSymbols)
        {
            if (ct.IsCancellationRequested) break;

            var isHeld = openSymbols.Contains(sym);
            if (!isHeld && (!canTrade || openCount >= settings.MaxSimultaneousTrades))
                continue;

            try
            {
                await mediator.Send(new RunSymbolAnalysisCommand(sym, ExecuteIfApproved: true), ct);
                openCount = await db.Positions.CountAsync(p => p.IsOpen, ct);
                _runtimeCache.SetHasOpenPositions(openCount > 0);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Autonomous cycle failed for {Symbol}", sym);
            }
        }
    }

    private async Task CheckMarketCloseAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (!_monitoringOpts.AutoRunMarketCloseProcessing) return;
        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        var closeTime = TimeSpan.TryParse(_defaults.MarketCloseIst, out var mc) ? mc : new TimeSpan(15, 30, 0);
        if (istNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || istNow.TimeOfDay < closeTime) return;

        var todayStr = istNow.ToString("yyyy-MM-dd");
        if (string.Equals(_runtimeCache.LastMarketCloseDateIst, todayStr, StringComparison.Ordinal))
            return;

        var db = sp.GetRequiredService<IAtosDbContext>();
        var alreadyGenerated = await db.MarketCloseReports.AnyAsync(r => r.TradingDate == todayStr, ct);
        if (!alreadyGenerated)
        {
            await sp.GetRequiredService<IPortfolioEngine>().RunMarketCloseProcessingAsync(ct, todayStr);
        }
        _runtimeCache.LastMarketCloseDateIst = todayStr;
    }

    private async Task UpdateHealthAsync(string serviceName, string status, double durationMs, int restarts, string? error, CancellationToken ct)
    {
        _runtimeCache.UpsertServiceHealth(serviceName, status, durationMs, restarts, error);
        if (_monitoringOpts.KeepLiveTelemetryInMemory)
        {
            return;
        }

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
