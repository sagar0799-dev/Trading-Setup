namespace ATOS.Domain.Entities;

public class MarketCandle : BaseEntity
{
    public string Symbol { get; set; } = string.Empty;
    public string Exchange { get; set; } = "NSE";
    public string Timeframe { get; set; } = "5m";
    public DateTime TimestampUtc { get; set; }
    public decimal Open { get; set; }
    public decimal High { get; set; }
    public decimal Low { get; set; }
    public decimal Close { get; set; }
    public long Volume { get; set; }
    public decimal DeliveryPercent { get; set; }
    public string Provider { get; set; } = "YahooFinance";
}

public class MarketQuoteSnapshot : BaseEntity
{
    public string Symbol { get; set; } = string.Empty;
    public string Exchange { get; set; } = "NSE";
    public decimal Ltp { get; set; }
    public decimal Open { get; set; }
    public decimal High { get; set; }
    public decimal Low { get; set; }
    public decimal PreviousClose { get; set; }
    public decimal ChangePercent { get; set; }
    public long Volume { get; set; }
    public decimal Vwap { get; set; }
    public long TotalBuyQuantity { get; set; }
    public long TotalSellQuantity { get; set; }
    public decimal BidAskImbalance { get; set; }
    public long OpenInterest { get; set; }
    public string Trend { get; set; } = "Sideways";
    public decimal LatestAiScore { get; set; }
    public string LatestDecision { get; set; } = "NO TRADE";
    public decimal LatestConfidence { get; set; }
    public decimal SuggestedEntry { get; set; }
    public decimal SuggestedStopLoss { get; set; }
    public decimal SuggestedTarget { get; set; }
    public int SuggestedQuantity { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
