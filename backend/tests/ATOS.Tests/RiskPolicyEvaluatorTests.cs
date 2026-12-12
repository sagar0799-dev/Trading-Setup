using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Domain.Services;
using Xunit;

namespace ATOS.Tests;

public class RiskPolicyEvaluatorTests
{
    private static SystemSettings DefaultSettings() => new()
    {
        TotalCapital = 1_000_000m,
        MaxDailyLossPercent = 1.0m,        // INR 10,000 max loss
        MinDailyTargetPercent = 3.0m,      // INR 30,000 target
        MaxDailyTargetPercent = 4.0m,      // INR 40,000 target
        MaxRiskPerTradePercent = 0.5m,     // INR 5,000 per trade
        MinRiskRewardRatio = 2.0m,
        MaxSimultaneousTrades = 3,
        ConfidenceThreshold = 72.0m,
        KillSwitchActive = false
    };

    [Fact]
    public void Evaluate_BlocksTrade_WhenDailyLossReachesOnePercent()
    {
        var settings = DefaultSettings();
        var req = new RiskCheckRequest("RELIANCE", TradeDirection.Buy, 1300m, 1290m, 1325m, 85m, 0, -10_000m, 900_000m);

        var result = RiskPolicyEvaluator.Evaluate(req, settings);

        Assert.False(result.Allowed);
        Assert.True(result.ShouldHaltTrading);
        Assert.Contains("DAILY LOSS LIMIT REACHED", result.Reason);
    }

    [Fact]
    public void Evaluate_HaltsTrading_WhenDailyProfitTargetThreePercentReached()
    {
        var settings = DefaultSettings();
        var req = new RiskCheckRequest("TCS", TradeDirection.Buy, 4200m, 4170m, 4270m, 90m, 0, 30_500m, 900_000m);

        var result = RiskPolicyEvaluator.Evaluate(req, settings);

        Assert.False(result.Allowed);
        Assert.True(result.ShouldHaltTrading);
        Assert.Contains("DAILY PROFIT TARGET REACHED", result.Reason);
    }

    [Fact]
    public void Evaluate_BlocksTrade_WhenKillSwitchIsActive()
    {
        var settings = DefaultSettings();
        settings.KillSwitchActive = true;
        var req = new RiskCheckRequest("INFY", TradeDirection.Buy, 1850m, 1840m, 1880m, 92m, 0, 0m, 900_000m);

        var result = RiskPolicyEvaluator.Evaluate(req, settings);

        Assert.False(result.Allowed);
        Assert.True(result.ShouldHaltTrading);
        Assert.Contains("KILL SWITCH ACTIVE", result.Reason);
    }

    [Fact]
    public void Evaluate_BlocksTrade_WhenConfidenceBelowThreshold()
    {
        var settings = DefaultSettings();
        var req = new RiskCheckRequest("HDFCBANK", TradeDirection.Buy, 1740m, 1730m, 1770m, 68m, 0, 0m, 900_000m);

        var result = RiskPolicyEvaluator.Evaluate(req, settings);

        Assert.False(result.Allowed);
        Assert.False(result.ShouldHaltTrading);
        Assert.Contains("NO TRADE", result.Reason);
    }

    [Fact]
    public void Evaluate_BlocksTrade_WhenRiskRewardTooLow()
    {
        var settings = DefaultSettings();
        // Risk = 10, Reward = 12 => R:R = 1.2 < 2.0
        var req = new RiskCheckRequest("SBIN", TradeDirection.Buy, 820m, 810m, 832m, 85m, 0, 0m, 900_000m);

        var result = RiskPolicyEvaluator.Evaluate(req, settings);

        Assert.False(result.Allowed);
        Assert.Contains("Risk/Reward ratio", result.Reason);
    }

    [Fact]
    public void Evaluate_ComputesPositionSizeWithinDailyBudget_WhenValid()
    {
        var settings = DefaultSettings();
        // Per trade risk budget = 0.5% of 1,000,000 = 5,000. Stop distance = 10 -> max 500 shares.
        // Available margin = 900,000 * 0.90 = 810,000 / 1,000 = 810 shares. Min(500, 810) = 500.
        var req = new RiskCheckRequest("RELIANCE", TradeDirection.Buy, 1000m, 990m, 1025m, 84m, 1, 0m, 900_000m);

        var result = RiskPolicyEvaluator.Evaluate(req, settings);

        Assert.True(result.Allowed);
        Assert.Equal(500, result.RecommendedQuantity);
        Assert.Equal(2.5m, result.RiskRewardRatio);
        Assert.Equal(5000m, result.RiskAmount);
    }
}
