using ATOS.Domain.Enums;

namespace ATOS.Domain.Entities;

public class AgentState : BaseEntity
{
    public string AgentName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public AgentStatus Status { get; set; } = AgentStatus.Idle;
    public DateTime? LastExecutionUtc { get; set; }
    public double DurationMs { get; set; }
    public long DataProcessedCount { get; set; }
    public string LastMessage { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
}

public class DataSourceState : BaseEntity
{
    public string SourceName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty; // Broker, Historical, News, Fundamentals
    public DataSourceStatus Status { get; set; } = DataSourceStatus.Connected;
    public double LatencyMs { get; set; }
    public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    public int RateLimitRemaining { get; set; } = 1000;
    public int RateLimitTotal { get; set; } = 1000;
    public int RequestsToday { get; set; }
    public string? LastError { get; set; }
    public string RecentLogsJson { get; set; } = "[]";
}

public class SystemSettings : BaseEntity
{
    public decimal TotalCapital { get; set; } = 1_000_000m; // INR 10,00,000 default
    public decimal MaxDailyLossPercent { get; set; } = 1.0m; // Strictly 1%
    public decimal MinDailyTargetPercent { get; set; } = 3.0m; // 3-4%
    public decimal MaxDailyTargetPercent { get; set; } = 4.0m;
    public decimal MaxRiskPerTradePercent { get; set; } = 0.5m;
    public decimal MinRiskRewardRatio { get; set; } = 1.8m;
    public int MaxSimultaneousTrades { get; set; } = 3;
    public decimal ConfidenceThreshold { get; set; } = 72.0m;
    public bool KillSwitchActive { get; set; }
    public bool PaperTradingMode { get; set; } = true;
    public bool PaperTradingStarted { get; set; } = false;
    public DateTime? PaperTradingStartedAtUtc { get; set; }
    public bool AutoTradingEnabled { get; set; } = false;
    public bool AutoDailyPaperSchedule { get; set; } = true;
    public string? LastAutoPaperSessionDateIst { get; set; }
    public string? LastPreMarketPrepDateIst { get; set; }
    public string TradingStartIst { get; set; } = "10:00";
    public string TradingEndIst { get; set; } = "15:00";
    public string ActiveStrategy { get; set; } = "AdaptiveMultiFactor";
    public string ActiveBroker { get; set; } = "Shoonya"; // Shoonya | Groww
    public string LlmProvider { get; set; } = "BuiltInQuantLLM";
    public string LlmModel { get; set; } = "gemini-2.5-flash";
    public string ShoonyaUserId { get; set; } = string.Empty;
    public string ShoonyaPassword { get; set; } = string.Empty;
    public string ShoonyaVendorCode { get; set; } = string.Empty;
    public string ShoonyaApiKey { get; set; } = string.Empty;
    public string ShoonyaTotpSecret { get; set; } = string.Empty;
    public string GrowwAccessToken { get; set; } = string.Empty;
    public string GrowwSegment { get; set; } = "CASH";
    public string NewsApiKey { get; set; } = string.Empty;
    public string GNewsApiKey { get; set; } = string.Empty;
    public string NotificationWebhookUrl { get; set; } = string.Empty;
    public string TrackedSymbolsCsv { get; set; } = "RELIANCE,TCS,HDFCBANK,INFY,ICICIBANK,SBIN,TATAMOTORS,BHARTIARTL,LT,AXISBANK";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailySessionSummary : BaseEntity
{
    public string TradingDate { get; set; } = DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd");
    public decimal StartingCapital { get; set; }
    public decimal RealizedPnl { get; set; }
    public decimal UnrealizedPnl { get; set; }
    public decimal TotalPnl => RealizedPnl + UnrealizedPnl;
    public bool DailyLossLimitReached { get; set; }
    public bool DailyTargetReached { get; set; }
    public bool TradingHalted { get; set; }
    public string? HaltReason { get; set; }
    public int TradesExecuted { get; set; }
    public int WinningTrades { get; set; }
    public int LosingTrades { get; set; }
}
