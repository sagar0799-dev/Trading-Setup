using ATOS.Domain.Entities;
using ATOS.Domain.Enums;

namespace ATOS.Domain.Services;

public sealed record RiskCheckRequest(
    string Symbol,
    TradeDirection Direction,
    decimal EntryPrice,
    decimal StopLoss,
    decimal TargetPrice,
    decimal ConfidenceScore,
    int ActiveOpenPositionsCount,
    decimal CurrentDailyPnl,
    decimal AvailableMargin
);

public sealed record RiskCheckResult(
    bool Allowed,
    int RecommendedQuantity,
    decimal RiskAmount,
    decimal RiskRewardRatio,
    decimal DailyLossUsedPercent,
    decimal DailyLossRemainingAmount,
    decimal DailyTargetProgressPercent,
    string Reason,
    bool ShouldHaltTrading
);

/// <summary>
/// Pure, non-bypassable Domain Risk Management Engine.
/// Prioritizes capital preservation: enforces 1% max daily loss and 3-4% daily profit target lock.
/// </summary>
public static class RiskPolicyEvaluator
{
    public static RiskCheckResult Evaluate(RiskCheckRequest request, SystemSettings settings)
    {
        var capital = settings.TotalCapital <= 0 ? 1m : settings.TotalCapital;
        var maxDailyLossAmount = capital * (settings.MaxDailyLossPercent / 100m);
        var minDailyTargetAmount = capital * (settings.MinDailyTargetPercent / 100m);

        var dailyLossUsed = request.CurrentDailyPnl < 0 ? Math.Abs(request.CurrentDailyPnl) : 0m;
        var dailyLossUsedPercent = Math.Round((dailyLossUsed / capital) * 100m, 4);
        var dailyLossRemaining = Math.Max(0m, maxDailyLossAmount - dailyLossUsed);
        var dailyTargetProgressPercent = Math.Round((request.CurrentDailyPnl / capital) * 100m, 4);

        if (settings.KillSwitchActive)
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                "KILL SWITCH ACTIVE: All trading operations are halted by risk override.", true);
        }

        if (request.Direction == TradeDirection.NoTrade)
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                "Decision is NO TRADE. Capital preserved.", false);
        }

        // Rule 1: Stop trading immediately when daily loss reaches 1% (or configured MaxDailyLossPercent)
        if (request.CurrentDailyPnl <= -maxDailyLossAmount)
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, 0m, dailyTargetProgressPercent,
                $"DAILY LOSS LIMIT REACHED: Loss of INR {dailyLossUsed:N2} reached {settings.MaxDailyLossPercent}% limit (INR {maxDailyLossAmount:N2}). Trading halted.",
                true);
        }

        // Rule 2: Stop trading immediately when daily target reaches 3-4%
        if (request.CurrentDailyPnl >= minDailyTargetAmount)
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                $"DAILY PROFIT TARGET REACHED: Profit of INR {request.CurrentDailyPnl:N2} ({dailyTargetProgressPercent:N2}%) met {settings.MinDailyTargetPercent}%-{settings.MaxDailyTargetPercent}% target. Trading halted to protect gains.",
                true);
        }

        // Rule 3: Confidence threshold check
        if (request.ConfidenceScore < settings.ConfidenceThreshold)
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                $"Confidence {request.ConfidenceScore:N1}% is below configured threshold {settings.ConfidenceThreshold:N1}%. Returning NO TRADE.",
                false);
        }

        // Rule 4: Max simultaneous trades
        if (request.ActiveOpenPositionsCount >= settings.MaxSimultaneousTrades)
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                $"Maximum simultaneous trades limit ({settings.MaxSimultaneousTrades}) reached.",
                false);
        }

        // Rule 5: Valid stop loss & risk-reward ratio
        var stopDistance = Math.Abs(request.EntryPrice - request.StopLoss);
        var rewardDistance = Math.Abs(request.TargetPrice - request.EntryPrice);

        if (request.EntryPrice <= 0 || stopDistance <= 0)
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                "Invalid entry or stop-loss price: stop distance must be strictly positive.",
                false);
        }

        if (request.Direction == TradeDirection.Buy && (request.StopLoss >= request.EntryPrice || request.TargetPrice <= request.EntryPrice))
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                "Invalid BUY brackets: StopLoss must be below Entry and Target must be above Entry.",
                false);
        }

        if (request.Direction == TradeDirection.Sell && (request.StopLoss <= request.EntryPrice || request.TargetPrice >= request.EntryPrice))
        {
            return new RiskCheckResult(false, 0, 0m, 0m, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                "Invalid SELL brackets: StopLoss must be above Entry and Target must be below Entry.",
                false);
        }

        var rr = Math.Round(rewardDistance / stopDistance, 2);
        if (rr < settings.MinRiskRewardRatio)
        {
            return new RiskCheckResult(false, 0, 0m, rr, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                $"Risk/Reward ratio {rr:N2} is below minimum {settings.MinRiskRewardRatio:N2}.",
                false);
        }

        // Rule 6: Position Sizing capped by per-trade risk AND remaining daily loss budget AND available margin
        var perTradeRiskBudget = capital * (settings.MaxRiskPerTradePercent / 100m);
        var effectiveRiskBudget = Math.Min(perTradeRiskBudget, dailyLossRemaining);
        var qtyByRisk = (int)Math.Floor(effectiveRiskBudget / stopDistance);
        var maxQtyByMargin = (int)Math.Floor((request.AvailableMargin * 0.90m) / request.EntryPrice);
        var recommendedQty = Math.Min(qtyByRisk, maxQtyByMargin);

        if (recommendedQty <= 0)
        {
            return new RiskCheckResult(false, 0, effectiveRiskBudget, rr, dailyLossUsedPercent, dailyLossRemaining, dailyTargetProgressPercent,
                "Calculated position size is 0 due to tight daily loss budget or insufficient margin.",
                false);
        }

        var actualRiskAmount = Math.Round(recommendedQty * stopDistance, 2);
        return new RiskCheckResult(
            true,
            recommendedQty,
            actualRiskAmount,
            rr,
            dailyLossUsedPercent,
            dailyLossRemaining,
            dailyTargetProgressPercent,
            $"Risk Check PASSED: Qty={recommendedQty}, Risk=INR {actualRiskAmount:N2}, R:R=1:{rr:N2}.",
            false);
    }
}
