namespace ATOS.Domain.Entities;

/// <summary>
/// Proprietary Market Memory record capturing significant market movers, root cause, and outcome for continuous learning.
/// </summary>
public class MarketMemoryRecord : BaseEntity
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string EventDate { get; set; } = string.Empty;
    public string EventTimeIst { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public string Sector { get; set; } = "Diversified";
    public string Industry { get; set; } = "Equities";
    public string MoveCategory { get; set; } = string.Empty; // +5% Mover, Volume Spike 3x, 52W High, Breakout, Reversal, Gap Up
    public decimal PriceMovePercent { get; set; }
    public decimal Price { get; set; }
    public long Volume { get; set; }
    public decimal RelativeVolume { get; set; }
    public decimal DeliveryPercent { get; set; }
    public string TechnicalIndicatorsJson { get; set; } = "{}";
    public string OrderFlowJson { get; set; } = "{}";
    public decimal BuyerSellerRatio { get; set; }
    public string NewsSummary { get; set; } = string.Empty;
    public string Sentiment { get; set; } = "Neutral";
    public string MarketRegime { get; set; } = "Sideways";
    public string SectorTrend { get; set; } = "Neutral";
    public string NiftyTrend { get; set; } = "Sideways";
    public decimal HistoricalSimilarityScore { get; set; }
    public string RootCauseExplanation { get; set; } = string.Empty;
    public string FinalOutcome { get; set; } = "Monitoring";
}

/// <summary>
/// Data-driven statistical pattern automatically discovered from the Market Memory Database.
/// </summary>
public class DiscoveredPattern : BaseEntity
{
    public string PatternName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SectorFilter { get; set; } = "ALL";
    public string TriggerCondition { get; set; } = string.Empty;
    public int OccurrencesCount { get; set; }
    public decimal WinRatePercent { get; set; }
    public decimal AvgReturnPercent { get; set; }
    public decimal AvgHoldingDays { get; set; }
    public decimal ConfidenceScore { get; set; }
    public bool Validated { get; set; } = true;
    public DateTime DiscoveredAtUtc { get; set; } = DateTime.UtcNow;
}
