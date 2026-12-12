namespace ATOS.Domain.Entities;

/// <summary>
/// Complete immutable trade ledger capturing full execution, cost, AI, sentiment, and exit telemetry.
/// </summary>
public class TradeLedgerEntry : BaseEntity
{
    public string TradeCode { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public string Sector { get; set; } = "General";
    public string Direction { get; set; } = "BUY";
    public DateTime BuyTimeUtc { get; set; }
    public DateTime SellTimeUtc { get; set; }
    public int Quantity { get; set; }
    public decimal EntryPrice { get; set; }
    public decimal ExitPrice { get; set; }
    public decimal GrossPnl { get; set; }
    public decimal BrokerageAndTaxes { get; set; }
    public decimal SlippageCost { get; set; }
    public decimal NetPnl { get; set; }
    public decimal ReturnPercent { get; set; }
    public double HoldingMinutes { get; set; }
    public decimal AiConfidence { get; set; }
    public string StrategyUsed { get; set; } = string.Empty;
    public string NewsSentiment { get; set; } = "Neutral";
    public string TechnicalSignals { get; set; } = string.Empty;
    public decimal RiskScore { get; set; }
    public string ExitReason { get; set; } = string.Empty;
    public bool IsPaperTrade { get; set; } = true;
}

/// <summary>
/// Daily market close report and next-session preparation artifact.
/// </summary>
public class MarketCloseReport : BaseEntity
{
    public string TradingDate { get; set; } = string.Empty;
    public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;
    public int TotalTrades { get; set; }
    public int WinningTrades { get; set; }
    public int LosingTrades { get; set; }
    public decimal NetPnl { get; set; }
    public decimal WinRatePercent { get; set; }
    public decimal MaxDrawdownPercent { get; set; }
    public string BestPerformingSymbol { get; set; } = string.Empty;
    public string WorstPerformingSymbol { get; set; } = string.Empty;
    public string NextSessionWatchlistCsv { get; set; } = string.Empty;
    public string SummaryReport { get; set; } = string.Empty;
    public string RetrainingInsights { get; set; } = string.Empty;
}

/// <summary>
/// Runtime supervision status for each continuous background service.
/// </summary>
public class BackgroundServiceHealth : BaseEntity
{
    public string ServiceName { get; set; } = string.Empty;
    public string Status { get; set; } = "Running"; // Running, Restarting, Failed, Stopped
    public DateTime LastHeartbeatUtc { get; set; } = DateTime.UtcNow;
    public int RestartCount { get; set; }
    public long CyclesCompleted { get; set; }
    public double LastCycleDurationMs { get; set; }
    public string LastStatusMessage { get; set; } = string.Empty;
    public string? LastError { get; set; }
}
