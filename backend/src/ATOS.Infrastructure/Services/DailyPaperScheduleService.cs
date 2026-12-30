using ATOS.Application.Configuration;
using ATOS.Application.Features.Trading;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Orchestrates the market-day lifecycle to minimize Azure compute & DB load:
/// 1) Pre-market (09:00–10:00 IST): refreshes news, quotes, candles, patterns, and ranks best setups.
/// 2) Paper Session (10:00–15:00 IST): starts daily paper trading automatically if one-time broker creds exist.
/// 3) Market Stop (15:00+ IST): closes open trades, pauses autonomous trading, and runs daily AI learning.
/// </summary>
public sealed class DailyPaperScheduleService
{
    private readonly IAtosDbContext _db;
    private readonly IShoonyaClient _shoonya;
    private readonly IMarketDataCollector _collector;
    private readonly IMarketIntelligenceEngine _intelligence;
    private readonly IPortfolioEngine _portfolio;
    private readonly IEventStreamPublisher _events;
    private readonly IMediator _mediator;
    private readonly PaperTradingOptions _paperOpts;
    private readonly MonitoringOptions _monitoringOpts;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILiveRuntimeCache? _runtimeCache;

    public DailyPaperScheduleService(
        IAtosDbContext db,
        IShoonyaClient shoonya,
        IMarketDataCollector collector,
        IMarketIntelligenceEngine intelligence,
        IPortfolioEngine portfolio,
        IEventStreamPublisher events,
        IMediator mediator,
        IOptions<PaperTradingOptions> paperOpts,
        IOptions<MonitoringOptions> monitoringOpts,
        IOptions<TradingDefaultsOptions> defaults,
        ILiveRuntimeCache? runtimeCache = null)
    {
        _db = db;
        _shoonya = shoonya;
        _collector = collector;
        _intelligence = intelligence;
        _portfolio = portfolio;
        _events = events;
        _mediator = mediator;
        _paperOpts = paperOpts.Value;
        _monitoringOpts = monitoringOpts.Value;
        _defaults = defaults.Value;
        _runtimeCache = runtimeCache;
    }

    public async Task EvaluateAndApplyAsync(DateTime utcNow, CancellationToken ct = default)
    {
        if (!_paperOpts.AutoStartOnMarketDays)
            return;

        var cachedSettings = _runtimeCache?.TryGetSettings();
        var settings = cachedSettings ?? await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings == null)
            return;

        if (cachedSettings == null)
            _runtimeCache?.SetSettings(settings);

        if (!settings.AutoDailyPaperSchedule || !settings.PaperTradingMode || settings.KillSwitchActive)
            return;

        var istNow = utcNow.AddMinutes(_defaults.IstOffsetMinutes);
        if (istNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            return;

        var preMarketStart = TimeSpan.TryParse(_monitoringOpts.PreMarketPrepStartIst, out var pm)
            ? pm
            : new TimeSpan(9, 0, 0);

        var startIst = TimeSpan.TryParse(
            !string.IsNullOrWhiteSpace(settings.TradingStartIst) ? settings.TradingStartIst : _paperOpts.AutoStartTimeIst,
            out var st)
            ? st
            : new TimeSpan(10, 0, 0);

        var endIst = TimeSpan.TryParse(
            !string.IsNullOrWhiteSpace(settings.TradingEndIst) ? settings.TradingEndIst : _paperOpts.AutoStopTimeIst,
            out var et)
            ? et
            : new TimeSpan(15, 0, 0);

        var todayStr = istNow.ToString("yyyy-MM-dd");
        var timeOfDay = istNow.TimeOfDay;

        if (timeOfDay < preMarketStart)
            return;

        var needsPreMarket = timeOfDay < endIst && !string.Equals(settings.LastPreMarketPrepDateIst, todayStr, StringComparison.Ordinal);
        var hasCreds = !_paperOpts.RequireOneTimeBrokerCredentials || HasSavedBrokerCredentials(settings);
        var inTradingWindow = timeOfDay >= startIst && timeOfDay < endIst;
        var needsSessionStart = inTradingWindow && hasCreds && !string.Equals(settings.LastAutoPaperSessionDateIst, todayStr, StringComparison.Ordinal);
        var needsBrokerLogin = inTradingWindow && hasCreds && string.Equals(settings.ActiveBroker, "Shoonya", StringComparison.OrdinalIgnoreCase) && !_shoonya.IsConnected;
        var needsSessionStop = timeOfDay >= endIst && hasCreds && string.Equals(settings.LastAutoPaperSessionDateIst, todayStr, StringComparison.Ordinal)
            && (settings.AutoTradingEnabled || (_paperOpts.RunDailyLearningAtStop && !string.Equals(_runtimeCache?.LastMarketCloseDateIst, todayStr, StringComparison.Ordinal)));

        // Fast zero-SQL exit when no lifecycle state transition is due
        if (!needsPreMarket && !needsSessionStart && !needsBrokerLogin && !needsSessionStop)
            return;

        // Reload tracked entity from DbContext before mutating/persisting state transitions
        if (cachedSettings != null)
        {
            settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
            if (settings == null) return;
        }

        // Phase 1: Pre-Market Prep (09:00 - 15:00 IST, runs once per market day before trading)
        if (timeOfDay < endIst && !string.Equals(settings.LastPreMarketPrepDateIst, todayStr, StringComparison.Ordinal))
        {
            await RunPreMarketPreparationAsync(settings, todayStr, utcNow, ct);
        }

        if (timeOfDay < startIst)
        {
            _runtimeCache?.SetSettings(settings);
            return;
        }

        if (_paperOpts.RequireOneTimeBrokerCredentials && !HasSavedBrokerCredentials(settings))
        {
            _runtimeCache?.SetSettings(settings);
            return;
        }

        // Auto square-off any stale carried-over positions from prior trading days so old slots never stay jammed
        var stalePositions = (await _db.Positions.Where(p => p.IsOpen).ToListAsync(ct))
            .Where(p => !string.Equals(
                p.OpenedAtUtc.AddMinutes(_defaults.IstOffsetMinutes).ToString("yyyy-MM-dd"),
                todayStr,
                StringComparison.Ordinal))
            .ToList();
        if (stalePositions.Count > 0)
        {
            var liveQuotes = _runtimeCache?.GetQuotesSnapshot();
            var quotes = liveQuotes is { Count: > 0 } ? liveQuotes : await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
            foreach (var pos in stalePositions)
            {
                var exitLtp = quotes.FirstOrDefault(q => q.Symbol == pos.Symbol)?.Ltp ?? pos.CurrentPrice;
                await _mediator.Send(new ClosePositionCommand(pos.Id, exitLtp, "Stale Multi-Day Intraday Auto Square-Off"), ct);
            }
        }

        // Phase 2: Market-Day Paper Session (10:00 - 15:00 IST)
        if (timeOfDay < endIst)
        {
            if (!string.Equals(settings.LastAutoPaperSessionDateIst, todayStr, StringComparison.Ordinal))
            {
                settings.PaperTradingStarted = true;
                settings.PaperTradingStartedAtUtc ??= utcNow;
                settings.AutoTradingEnabled = true;
                settings.LastAutoPaperSessionDateIst = todayStr;
                settings.UpdatedAtUtc = utcNow;
                await _db.SaveChangesAsync(ct);

                await _events.PublishAsync(
                    EventCategory.System,
                    EventSeverity.Success,
                    "DailyPaperScheduler",
                    $"Daily Paper Session Started ({startIst:hh\\:mm}–{endIst:hh\\:mm} IST)",
                    $"One-time broker credentials verified ({settings.ActiveBroker}). Auto-started Paper Trading & AI Learning for {todayStr}.",
                    ct: ct);
            }

            if (string.Equals(settings.ActiveBroker, "Shoonya", StringComparison.OrdinalIgnoreCase) && !_shoonya.IsConnected)
            {
                await _shoonya.LoginAsync(settings, otpOverride: null, forceLiveAuth: false, ct);
            }

            _runtimeCache?.SetSettings(settings);
            return;
        }

        // Phase 3: Market Stop (15:00+ IST): square-off open trades, pause autonomous trading, and run AI learning
        if (string.Equals(settings.LastAutoPaperSessionDateIst, todayStr, StringComparison.Ordinal))
        {
            var openPositions = await _db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
            if (openPositions.Count > 0)
            {
                var liveQuotes = _runtimeCache?.GetQuotesSnapshot();
                var quotes = liveQuotes is { Count: > 0 } ? liveQuotes : await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
                foreach (var pos in openPositions)
                {
                    var exitLtp = quotes.FirstOrDefault(q => q.Symbol == pos.Symbol)?.Ltp ?? pos.CurrentPrice;
                    await _mediator.Send(new ClosePositionCommand(pos.Id, exitLtp, $"Daily Paper Session Stop ({endIst:hh\\:mm} IST)"), ct);
                }
            }

            if (settings.AutoTradingEnabled)
            {
                settings.AutoTradingEnabled = false;
                settings.UpdatedAtUtc = utcNow;
                await _db.SaveChangesAsync(ct);

                await _events.PublishAsync(
                    EventCategory.System,
                    EventSeverity.Info,
                    "DailyPaperScheduler",
                    $"Daily Paper Session Stopped ({endIst:hh\\:mm} IST)",
                    $"Closed trades and paused autonomous service at {endIst:hh\\:mm} IST for {todayStr}. Multi-day evaluation preserved for tomorrow {startIst:hh\\:mm} IST.",
                    ct: ct);
            }

            if (_paperOpts.RunDailyLearningAtStop)
            {
                var alreadyProcessed = await _db.MarketCloseReports.AnyAsync(r => r.TradingDate == todayStr, ct);
                if (!alreadyProcessed)
                {
                    await _portfolio.RunMarketCloseProcessingAsync(ct, todayStr);
                }
                if (_runtimeCache != null)
                    _runtimeCache.LastMarketCloseDateIst = todayStr;
            }
        }

        _runtimeCache?.SetSettings(settings);
    }

    private async Task RunPreMarketPreparationAsync(SystemSettings settings, string todayStr, DateTime utcNow, CancellationToken ct)
    {
        await _collector.RefreshNewsAsync(ct);
        var quotes = await _collector.RefreshQuotesAsync(persistToDb: true, ct);

        var tracked = (string.IsNullOrWhiteSpace(settings.TrackedSymbolsCsv)
                ? _defaults.TrackedSymbolsCsv
                : settings.TrackedSymbolsCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        foreach (var sym in tracked)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await _collector.GetOrFetchHistoricalCandlesAsync(sym, _defaults.DefaultTimeframe, _defaults.AnalysisCandleCount, ct);
                await _mediator.Send(new RunSymbolAnalysisCommand(sym, ExecuteIfApproved: false, IsAutonomous: true), ct);
            }
            catch
            {
                // Keep pre-market prep resilient per symbol
            }
        }

        await _intelligence.LearnFromDiscoveryUniverseAsync(ct);

        settings.LastPreMarketPrepDateIst = todayStr;
        settings.UpdatedAtUtc = utcNow;
        await _db.SaveChangesAsync(ct);

        await _events.PublishAsync(
            EventCategory.System,
            EventSeverity.Info,
            "PreMarketPrep",
            $"Pre-Market Intelligence Ready ({todayStr})",
            $"Synced news, {quotes.Count} live NSE quotes, historical candles, and pre-ranked candidate trades prior to {settings.TradingStartIst} IST open.",
            ct: ct);
    }

    public static bool HasSavedBrokerCredentials(SystemSettings settings)
    {
        var hasShoonya = !string.IsNullOrWhiteSpace(settings.ShoonyaUserId)
            && (!string.IsNullOrWhiteSpace(settings.ShoonyaPassword) || !string.IsNullOrWhiteSpace(settings.ShoonyaApiKey));
        var hasGroww = !string.IsNullOrWhiteSpace(settings.GrowwAccessToken);
        return hasShoonya || hasGroww;
    }
}
