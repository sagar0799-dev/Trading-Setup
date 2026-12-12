using ATOS.Domain.Enums;

namespace ATOS.Domain.Entities;

public class NewsArticle : BaseEntity
{
    public string? Symbol { get; set; }
    public string? Sector { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Sentiment { get; set; } = "Neutral"; // Positive, Negative, Neutral
    public decimal SentimentScore { get; set; } // -1.0 to 1.0
    public string ShortTermImpact { get; set; } = "Neutral";
    public string MediumTermImpact { get; set; } = "Neutral";
    public string LongTermImpact { get; set; } = "Neutral";
    public DateTime PublishedAtUtc { get; set; } = DateTime.UtcNow;
}

public class TradeDecision : BaseEntity
{
    public string Symbol { get; set; } = string.Empty;
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public decimal CurrentPrice { get; set; }

    // Component Scores (0 - 100)
    public decimal TechnicalScore { get; set; }
    public decimal PriceActionScore { get; set; }
    public decimal VolumeScore { get; set; }
    public decimal OrderFlowScore { get; set; }
    public decimal HistoricalScore { get; set; }
    public decimal NewsScore { get; set; }
    public decimal MarketTrendScore { get; set; }
    public decimal SectorScore { get; set; }
    public decimal VolatilityScore { get; set; }
    public decimal RiskRewardScore { get; set; }
    public decimal AiConfidenceScore { get; set; }

    public decimal FinalScore { get; set; }
    public decimal ConfidenceThreshold { get; set; }
    public TradeDirection Decision { get; set; } = TradeDirection.NoTrade;
    public MarketRegime MarketRegime { get; set; } = MarketRegime.Sideways;

    public bool RiskApproved { get; set; }
    public string? RiskRejectionReason { get; set; }
    public decimal SuggestedEntry { get; set; }
    public decimal SuggestedStopLoss { get; set; }
    public decimal SuggestedTarget { get; set; }
    public int SuggestedQuantity { get; set; }
    public string HumanExplanation { get; set; } = string.Empty;
    public string IndicatorsSnapshotJson { get; set; } = "{}";
    public string PatternMatchSummary { get; set; } = string.Empty;
    public string DecisionHierarchyJson { get; set; } = "[]";
    public string TraderChecklistJson { get; set; } = "[]";
    public string StructuredRationaleJson { get; set; } = "{}";
}
