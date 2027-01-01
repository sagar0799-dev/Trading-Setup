using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Infrastructure.Services;

public class RiskManagementEngine : IRiskManagementEngine
{
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;

    public RiskManagementEngine(IAtosDbContext db, IEventStreamPublisher events)
    {
        _db = db;
        _events = events;
    }

    public async Task<(bool CanTrade, string Reason, DailySessionSummary Session)> CanTradeAsync(CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
        var todayIst = DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd");

        var session = await _db.DailySessions.FirstOrDefaultAsync(s => s.TradingDate == todayIst, ct);
        if (session == null)
        {
            session = new DailySessionSummary
            {
                TradingDate = todayIst,
                StartingCapital = settings.TotalCapital
            };
            _db.DailySessions.Add(session);
            await _db.SaveChangesAsync(ct);
        }

        var openPositions = await _db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
        var newUnrealized = openPositions.Sum(p => p.UnrealizedPnl);
        var changed = session.UnrealizedPnl != newUnrealized;
        session.UnrealizedPnl = newUnrealized;
        var currentDailyPnl = session.TotalPnl;
        var capital = settings.TotalCapital <= 0 ? 1m : settings.TotalCapital;

        var maxDailyLoss = capital * (settings.MaxDailyLossPercent / 100m);
        var minDailyTarget = capital * (settings.MinDailyTargetPercent / 100m);

        if (settings.KillSwitchActive)
        {
            if (!session.TradingHalted || session.HaltReason != "Kill Switch Active")
            {
                session.TradingHalted = true;
                session.HaltReason = "Kill Switch Active";
                changed = true;
            }
            if (changed) await _db.SaveChangesAsync(ct);
            return (false, "Kill Switch is active.", session);
        }

        if (currentDailyPnl <= -maxDailyLoss)
        {
            if (!session.DailyLossLimitReached)
            {
                session.DailyLossLimitReached = true;
                session.TradingHalted = true;
                session.HaltReason = $"Daily loss reached {settings.MaxDailyLossPercent}% limit.";
                await _db.SaveChangesAsync(ct);
                await _events.PublishAsync(EventCategory.Risk, EventSeverity.Critical, "RiskManagementAgent",
                    "DAILY LOSS LIMIT HIT (1%)", session.HaltReason, null, new { currentDailyPnl, maxDailyLoss }, ct: ct);
            }
            else if (changed)
            {
                await _db.SaveChangesAsync(ct);
            }
            return (false, session.HaltReason ?? "Daily loss limit reached.", session);
        }

        if (currentDailyPnl >= minDailyTarget)
        {
            if (!session.DailyTargetReached)
            {
                session.DailyTargetReached = true;
                session.TradingHalted = true;
                session.HaltReason = $"Daily profit target ({settings.MinDailyTargetPercent}%-{settings.MaxDailyTargetPercent}%) achieved.";
                await _db.SaveChangesAsync(ct);
                await _events.PublishAsync(EventCategory.Risk, EventSeverity.Success, "RiskManagementAgent",
                    "DAILY TARGET ACHIEVED (3-4%)", session.HaltReason, null, new { currentDailyPnl, minDailyTarget }, ct: ct);
            }
            else if (changed)
            {
                await _db.SaveChangesAsync(ct);
            }
            return (false, session.HaltReason ?? "Daily target reached.", session);
        }

        if (session.TradingHalted || session.HaltReason != null)
        {
            session.TradingHalted = false;
            session.HaltReason = null;
            changed = true;
        }
        if (changed) await _db.SaveChangesAsync(ct);
        return (true, "Risk checks green.", session);
    }

    public async Task<RiskCheckResult> EvaluateTradeAsync(
        string symbol,
        TradeDirection direction,
        decimal entryPrice,
        decimal stopLoss,
        decimal targetPrice,
        decimal confidenceScore,
        CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
        var (_, _, session) = await CanTradeAsync(ct);
        var openPositions = await _db.Positions.Where(p => p.IsOpen).ToListAsync(ct);

        var deployedCapital = openPositions.Sum(p => p.AverageEntryPrice * p.Quantity);
        var availableMargin = Math.Max(0m, settings.TotalCapital - deployedCapital);

        var request = new RiskCheckRequest(
            symbol,
            direction,
            entryPrice,
            stopLoss,
            targetPrice,
            confidenceScore,
            openPositions.Count,
            session.TotalPnl,
            availableMargin
        );

        var result = RiskPolicyEvaluator.Evaluate(request, settings);

        if (result.ShouldHaltTrading && !session.TradingHalted)
        {
            session.TradingHalted = true;
            session.HaltReason = result.Reason;
            await _db.SaveChangesAsync(ct);
        }

        await _events.PublishAsync(
            EventCategory.Risk,
            result.Allowed ? EventSeverity.Success : EventSeverity.Warning,
            "RiskManagementAgent",
            result.Allowed ? $"Risk Check Passed: {symbol}" : $"Risk Gate Blocked: {symbol}",
            result.Reason,
            symbol,
            result,
            ct: ct);

        return result;
    }

    public async Task ActivateKillSwitchAsync(string reason, CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings != null)
        {
            settings.KillSwitchActive = true;
            settings.AutoTradingEnabled = false;
            settings.UpdatedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        await _events.PublishAsync(EventCategory.Risk, EventSeverity.Critical, "RiskManagementAgent",
            "KILL SWITCH ACTIVATED", reason, null, new { reason }, ct: ct);
    }

    public async Task DeactivateKillSwitchAsync(CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings != null)
        {
            settings.KillSwitchActive = false;
            settings.UpdatedAtUtc = DateTime.UtcNow;

            var todayIst = DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd");
            var session = await _db.DailySessions.FirstOrDefaultAsync(s => s.TradingDate == todayIst, ct);
            if (session != null && session.StartingCapital > 0 && settings.TotalCapital > 0 && session.StartingCapital != settings.TotalCapital)
            {
                // Capital was resized mid-day (e.g. INR 10L -> INR 10k); re-anchor today's risk cap cleanly without altering TradeLedgers
                session.StartingCapital = settings.TotalCapital;
                session.RealizedPnl = 0m;
                session.DailyLossLimitReached = false;
                session.DailyTargetReached = false;
                session.TradingHalted = false;
                session.HaltReason = null;
            }
            else if (session != null && session.TradingHalted && !session.DailyLossLimitReached && !session.DailyTargetReached)
            {
                session.TradingHalted = false;
                session.HaltReason = null;
            }

            await _db.SaveChangesAsync(ct);
        }

        await _events.PublishAsync(EventCategory.Risk, EventSeverity.Info, "RiskManagementAgent",
            "Kill Switch Reset", "Kill switch deactivated by operator. Risk limits remain strictly enforced.", ct: ct);
    }
}
