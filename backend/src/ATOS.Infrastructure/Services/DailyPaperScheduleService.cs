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
/// Evaluates the daily market-hours Paper Trading & AI Learning schedule (default 10:00 AM – 3:00 PM IST, Mon–Fri).
/// Requires saved one-time broker credentials before auto-starting Paper Trading.
/// </summary>
public sealed class DailyPaperScheduleService
{
    private readonly IAtosDbContext _db;
    private readonly IShoonyaClient _shoonya;
    private readonly IPortfolioEngine _portfolio;
    private readonly IEventStreamPublisher _events;
    private readonly IMediator _mediator;
    private readonly PaperTradingOptions _paperOpts;
    private readonly TradingDefaultsOptions _defaults;

    public DailyPaperScheduleService(
        IAtosDbContext db,
        IShoonyaClient shoonya,
        IPortfolioEngine portfolio,
        IEventStreamPublisher events,
        IMediator mediator,
        IOptions<PaperTradingOptions> paperOpts,
        IOptions<TradingDefaultsOptions> defaults)
    {
        _db = db;
        _shoonya = shoonya;
        _portfolio = portfolio;
        _events = events;
        _mediator = mediator;
        _paperOpts = paperOpts.Value;
        _defaults = defaults.Value;
    }

    public async Task EvaluateAndApplyAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings == null
            || !_paperOpts.AutoStartOnMarketDays
            || !settings.AutoDailyPaperSchedule
            || !settings.PaperTradingMode
            || settings.KillSwitchActive)
        {
            return;
        }

        var istNow = utcNow.AddMinutes(_defaults.IstOffsetMinutes);
        if (istNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            return;

        if (_paperOpts.RequireOneTimeBrokerCredentials && !HasSavedBrokerCredentials(settings))
            return;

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

        if (timeOfDay < startIst)
            return;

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

            return;
        }

        // At or after daily stop time (e.g. 15:00 IST): close remaining intraday positions, pause daily entries, and run AI learning
        if (string.Equals(settings.LastAutoPaperSessionDateIst, todayStr, StringComparison.Ordinal))
        {
            var openPositions = await _db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
            if (openPositions.Count > 0)
            {
                var quotes = await _db.MarketQuotes.ToListAsync(ct);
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
                    $"Market-day paper trading paused at {endIst:hh\\:mm} IST for {todayStr}. Multi-day evaluation tracking remains active until tomorrow {startIst:hh\\:mm} IST.",
                    ct: ct);
            }

            if (_paperOpts.RunDailyLearningAtStop)
            {
                var alreadyProcessed = await _db.MarketCloseReports.AnyAsync(r => r.TradingDate == todayStr, ct);
                if (!alreadyProcessed)
                {
                    await _portfolio.RunMarketCloseProcessingAsync(ct, todayStr);
                }
            }
        }
    }

    public static bool HasSavedBrokerCredentials(SystemSettings settings)
    {
        var hasShoonya = !string.IsNullOrWhiteSpace(settings.ShoonyaUserId)
            && (!string.IsNullOrWhiteSpace(settings.ShoonyaPassword) || !string.IsNullOrWhiteSpace(settings.ShoonyaApiKey));
        var hasGroww = !string.IsNullOrWhiteSpace(settings.GrowwAccessToken);
        return hasShoonya || hasGroww;
    }
}
