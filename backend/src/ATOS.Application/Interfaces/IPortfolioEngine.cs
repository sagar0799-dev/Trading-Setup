using ATOS.Domain.Entities;

namespace ATOS.Application.Interfaces;

public sealed record PortfolioAllocationItem(
    string Symbol,
    string Sector,
    decimal WeightPercent,
    decimal AllocatedCapital,
    int RecommendedQuantity,
    decimal CurrentPrice,
    decimal ConfidenceScore,
    decimal ExpectedReturnPercent,
    decimal ExpectedRiskPercent,
    string CorrelationGroup
);

public sealed record PortfolioSellRecommendation(
    string Symbol,
    string Sector,
    string Reason,
    decimal CurrentConfidence
);

public sealed record PortfolioAllocationPlan(
    decimal TotalCapital,
    decimal CashReservePercent,
    decimal CashReserveAmount,
    decimal AllocatedPercent,
    decimal DiversificationScore,
    Dictionary<string, decimal> SectorWeights,
    IReadOnlyList<PortfolioAllocationItem> Allocations,
    IReadOnlyList<PortfolioSellRecommendation> StocksToSell,
    string Rationale
);

public sealed record RotationRecommendation(
    bool ShouldRotate,
    string? ExitSymbol,
    decimal ExitConfidence,
    string? EnterSymbol,
    decimal EnterConfidence,
    decimal ConfidenceDelta,
    decimal EstimatedTurnoverCostPercent,
    string Reason
);

public sealed record DailyPerformancePoint(
    string Date,
    decimal NetPnl,
    decimal ReturnPercent,
    int TradesCount
);

public sealed record PaperTradingSummaryDto(
    bool Started,
    DateTime? StartedAtUtc,
    int DurationDays,
    int EvaluationPeriodDays,
    decimal InitialCapital,
    decimal CurrentCapital,
    decimal TotalProfit,
    decimal TotalLoss,
    decimal NetProfit,
    decimal ReturnPercent,
    int TotalTrades,
    int WinningTrades,
    int LosingTrades,
    decimal? WinRatePercent,
    decimal? LossRatePercent,
    decimal MaxDrawdownPercent,
    decimal LargestWinner,
    decimal LargestLoser,
    int OpenPositionsCount,
    int ClosedPositionsCount,
    string Status,
    IReadOnlyList<DailyPerformancePoint> DailyPerformance,
    Dictionary<string, decimal> PortfolioAllocation
);

public sealed record LivePositionCardDto(
    Guid Id,
    string Symbol,
    string Sector,
    string Side,
    int Quantity,
    decimal EntryPrice,
    decimal CurrentPrice,
    decimal UnrealizedPnl,
    decimal ReturnPercent,
    decimal StopLoss,
    decimal TargetPrice,
    decimal TrailingStop,
    decimal AiConfidence,
    double TimeSinceEntryMinutes,
    string NewsSentiment,
    string BuyerSellerPressure,
    decimal ImbalancePercent
);

public interface IPortfolioEngine
{
    Task<PortfolioAllocationPlan> BuildAllocationPlanAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RotationRecommendation>> EvaluateRotationsAsync(CancellationToken ct = default);
    Task<PaperTradingSummaryDto> GetPaperTradingSummaryAsync(CancellationToken ct = default);
    Task<PaperTradingSummaryDto> StartPaperTradingAsync(CancellationToken ct = default);
    Task<PaperTradingSummaryDto> StopPaperTradingAsync(CancellationToken ct = default);
    Task<IReadOnlyList<LivePositionCardDto>> GetLivePositionCardsAsync(CancellationToken ct = default);
    Task<MarketCloseReport> RunMarketCloseProcessingAsync(CancellationToken ct = default, string? tradingDateIst = null);
}
