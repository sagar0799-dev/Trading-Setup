using ATOS.Domain.Enums;

namespace ATOS.Domain.Entities;

public class TradeOrder : BaseEntity
{
    public string Symbol { get; set; } = string.Empty;
    public string Exchange { get; set; } = "NSE";
    public TradeDirection Direction { get; set; }
    public int Quantity { get; set; }
    public string OrderType { get; set; } = "LIMIT"; // LIMIT, MKT, SL-LMT
    public string ProductType { get; set; } = "I"; // I (MIS Intraday), C (CNC)
    public decimal Price { get; set; }
    public decimal TriggerPrice { get; set; }
    public decimal StopLoss { get; set; }
    public decimal TargetPrice { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Pending;
    public string BrokerOrderId { get; set; } = string.Empty;
    public string RequestPayloadJson { get; set; } = "{}";
    public string ResponsePayloadJson { get; set; } = "{}";
    public string? RejectionReason { get; set; }
    public Guid? DecisionId { get; set; }
    public bool IsPaperTrade { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Position : BaseEntity
{
    public string Symbol { get; set; } = string.Empty;
    public string Exchange { get; set; } = "NSE";
    public TradeDirection Side { get; set; }
    public int Quantity { get; set; }
    public decimal AverageEntryPrice { get; set; }
    public decimal CurrentPrice { get; set; }
    public decimal StopLoss { get; set; }
    public decimal TrailingStop { get; set; }
    public decimal TargetPrice { get; set; }
    public decimal UnrealizedPnl { get; set; }
    public decimal RealizedPnl { get; set; }
    public bool IsOpen { get; set; } = true;
    public Guid? DecisionId { get; set; }
    public DateTime OpenedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAtUtc { get; set; }
}

public class TradeLearningRecord : BaseEntity
{
    public Guid? OrderId { get; set; }
    public Guid? DecisionId { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string Direction { get; set; } = "BUY";
    public decimal EntryPrice { get; set; }
    public decimal ExitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal Pnl { get; set; }
    public decimal PnlPercent { get; set; }
    public string Outcome { get; set; } = "WIN"; // WIN, LOSS, BREAKEVEN
    public string WhyTaken { get; set; } = string.Empty;
    public string IndicatorsJson { get; set; } = "{}";
    public string NewsJson { get; set; } = "[]";
    public string OrderFlowJson { get; set; } = "{}";
    public string VolumeJson { get; set; } = "{}";
    public string MarketRegime { get; set; } = "Sideways";
    public string AiReasoning { get; set; } = string.Empty;
    public string LessonsLearned { get; set; } = string.Empty;
    public string? ScreenshotRef { get; set; }
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
}
