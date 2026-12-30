using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Domain.Services;

namespace ATOS.Application.Interfaces;

public interface IEventStreamPublisher
{
    Task<SystemEvent> PublishAsync(
        EventCategory category,
        EventSeverity severity,
        string source,
        string title,
        string message,
        string? symbol = null,
        object? payload = null,
        string? correlationId = null,
        CancellationToken ct = default);

    Task BroadcastQuoteAsync(MarketQuoteSnapshot quote, CancellationToken ct = default);
    Task BroadcastAgentStateAsync(AgentState agent, CancellationToken ct = default);
    Task BroadcastDecisionAsync(TradeDecision decision, CancellationToken ct = default);
    Task BroadcastOrderAsync(TradeOrder order, CancellationToken ct = default);
}

public sealed record ShoonyaOrderRequest(
    string Symbol,
    string Exchange,
    TradeDirection Direction,
    int Quantity,
    string OrderType,
    string ProductType,
    decimal Price,
    decimal TriggerPrice,
    decimal StopLoss,
    decimal TargetPrice,
    bool IsPaperTrade
);

public sealed record ShoonyaOrderResponse(
    bool Success,
    string BrokerOrderId,
    OrderStatus Status,
    decimal ExecutedPrice,
    string RequestPayloadJson,
    string ResponsePayloadJson,
    string? ErrorMessage
);

public sealed record ShoonyaConnectionStatus(
    bool Connected,
    string Mode,
    string? UserId,
    string? LastError
);

public interface IShoonyaClient
{
    bool IsConnected { get; }
    ShoonyaConnectionStatus GetStatus();
    Task<(bool Success, string Message)> LoginAsync(SystemSettings settings, string? otpOverride = null, bool forceLiveAuth = false, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task<MarketQuoteSnapshot?> GetQuoteAsync(string symbol, string exchange = "NSE", CancellationToken ct = default);
    Task<ShoonyaOrderResponse> PlaceOrderAsync(ShoonyaOrderRequest request, CancellationToken ct = default);
    Task<ShoonyaOrderResponse> ModifyOrderAsync(string brokerOrderId, decimal newPrice, decimal newTriggerPrice, int quantity, CancellationToken ct = default);
    Task<ShoonyaOrderResponse> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default);
    Task<ShoonyaOrderResponse> ExitPositionAsync(Position position, CancellationToken ct = default);
}

public interface IRiskManagementEngine
{
    Task<RiskCheckResult> EvaluateTradeAsync(
        string symbol,
        TradeDirection direction,
        decimal entryPrice,
        decimal stopLoss,
        decimal targetPrice,
        decimal confidenceScore,
        CancellationToken ct = default);

    Task<(bool CanTrade, string Reason, DailySessionSummary Session)> CanTradeAsync(CancellationToken ct = default);
    Task ActivateKillSwitchAsync(string reason, CancellationToken ct = default);
    Task DeactivateKillSwitchAsync(CancellationToken ct = default);
}

public sealed record PeerSnapshot(string Symbol, decimal Score, string Trend);

public sealed record LearnedPatternContext(
    int MatchedMemoriesCount,
    decimal HistoricalWinRatePercent,
    decimal AvgHistoricalReturnPercent,
    string? BestArchetypeName,
    decimal BestArchetypeWinRate,
    decimal ArchetypeConfidence,
    decimal ComputedRvol,
    bool VolumeCompressionDetected,
    bool IsEarlyBreakoutZone,
    bool IsOverextended
);

public sealed record AiAnalysisRequest(
    string Symbol,
    MarketQuoteSnapshot Quote,
    IReadOnlyList<MarketCandle> Candles,
    IReadOnlyList<NewsArticle> News,
    SystemSettings Settings,
    IReadOnlyList<PeerSnapshot>? Peers = null,
    LearnedPatternContext? LearnedContext = null
);

public sealed record AiAnalysisResponse(
    string Symbol,
    decimal TechnicalScore,
    decimal PriceActionScore,
    decimal VolumeScore,
    decimal OrderFlowScore,
    decimal HistoricalScore,
    decimal NewsScore,
    decimal MarketTrendScore,
    decimal SectorScore,
    decimal VolatilityScore,
    decimal RiskRewardScore,
    decimal AiConfidenceScore,
    decimal FinalScore,
    TradeDirection Decision,
    MarketRegime MarketRegime,
    decimal SuggestedEntry,
    decimal SuggestedStopLoss,
    decimal SuggestedTarget,
    string HumanExplanation,
    string IndicatorsSnapshotJson,
    string PatternMatchSummary,
    Dictionary<string, double> AgentDurationsMs,
    string DecisionHierarchyJson = "[]",
    string TraderChecklistJson = "[]",
    string StructuredRationaleJson = "{}"
);

public sealed record BacktestRequestDto(
    string Symbol,
    string Strategy,
    int LookbackDays,
    decimal InitialCapital,
    decimal ConfidenceThreshold
);

public sealed record BacktestResultDto(
    string Symbol,
    string Strategy,
    int TotalTrades,
    double WinRate,
    double MaxDrawdownPercent,
    decimal NetProfit,
    double SharpeRatio,
    double ProfitFactor,
    int MaxLosingStreak,
    List<BacktestEquityPoint> EquityCurve,
    List<BacktestTradeLog> Trades
);

public sealed record BacktestEquityPoint(string Date, decimal Equity, decimal DrawdownPercent);
public sealed record BacktestTradeLog(string Date, string Direction, decimal Entry, decimal Exit, decimal Pnl, string Reason);

public interface IAiServiceClient
{
    Task<AiAnalysisResponse> AnalyzeSymbolAsync(AiAnalysisRequest request, CancellationToken ct = default);
    Task<BacktestResultDto> RunBacktestAsync(BacktestRequestDto request, IReadOnlyList<MarketCandle> candles, CancellationToken ct = default);
    Task<string> AskAssistantAsync(string question, object contextPayload, CancellationToken ct = default);
}

public interface IMarketDataCollector
{
    Task<IReadOnlyList<MarketQuoteSnapshot>> RefreshQuotesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MarketQuoteSnapshot>> RefreshQuotesAsync(bool persistToDb, CancellationToken ct = default) => RefreshQuotesAsync(ct);
    Task<IReadOnlyList<MarketCandle>> GetOrFetchHistoricalCandlesAsync(string symbol, string timeframe = "5m", int count = 120, CancellationToken ct = default);
    Task<IReadOnlyList<NewsArticle>> RefreshNewsAsync(CancellationToken ct = default);
}
