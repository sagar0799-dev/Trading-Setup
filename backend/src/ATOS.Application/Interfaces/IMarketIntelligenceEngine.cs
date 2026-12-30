using ATOS.Domain.Entities;

namespace ATOS.Application.Interfaces;

public sealed record MoverSummary(
    string Symbol,
    string Sector,
    string Industry,
    decimal Price,
    decimal ChangePercent,
    long Volume,
    decimal RelativeVolume,
    string CategoryTag
);

public sealed record SectorRotationItem(
    string Sector,
    decimal AvgChangePercent,
    int AdvancingCount,
    int DecliningCount,
    string Status
);

public sealed record MarketBreadthDto(
    int Advancing,
    int Declining,
    int Unchanged,
    decimal AdvanceDeclineRatio,
    string MarketTone
);

public sealed record MarketIntelligenceSnapshotDto(
    MarketBreadthDto MarketBreadth,
    IReadOnlyList<SectorRotationItem> SectorRotation,
    IReadOnlyList<MoverSummary> TopGainers,
    IReadOnlyList<MoverSummary> TopLosers,
    IReadOnlyList<MoverSummary> GainersOver3Pct,
    IReadOnlyList<MoverSummary> GainersOver5Pct,
    IReadOnlyList<MoverSummary> GainersOver7Pct,
    IReadOnlyList<MoverSummary> GainersOver9Pct,
    IReadOnlyList<MoverSummary> VolumeSpikes,
    IReadOnlyList<MoverSummary> BreakoutsAndHighs,
    IReadOnlyList<MoverSummary> GapAndCircuitAlerts
);

public sealed record SimilarPatternSearchResultDto(
    string Symbol,
    string QueryCriteria,
    int FoundMatchesCount,
    decimal WinRatePercent,
    decimal AvgReturnPercent,
    decimal AvgHoldingDays,
    decimal ConfidenceScore,
    IReadOnlyList<MarketMemoryRecord> MatchingEvents
);

public sealed record BreakoutLearningReportDto(
    string Symbol,
    int CandlesEvaluated,
    int SurgesLearnedCount,
    int OutcomesUpdatedCount,
    IReadOnlyList<MarketMemoryRecord> LearnedEvents,
    IReadOnlyList<DiscoveredPattern> TopPatterns,
    string Summary
);

public sealed record WinningConditionStatDto(
    string Condition,
    int Occurrences,
    decimal SharePercent,
    decimal AvgWinnerReturnPercent
);

public sealed record DailyWinnersReportDto(
    string TradingDate,
    IReadOnlyList<string> AvailableDates,
    IReadOnlyList<DailyWinnerRecord> Winners,
    IReadOnlyList<WinningConditionStatDto> TopConditions,
    string Summary
);

public interface IMarketIntelligenceEngine
{
    Task<MarketIntelligenceSnapshotDto> GetSnapshotAsync(CancellationToken ct = default);
    Task<MarketMemoryRecord?> EvaluateQuoteMoveAsync(MarketQuoteSnapshot quote, string correlationId, CancellationToken ct = default);
    Task<BreakoutLearningReportDto> LearnFromSymbolBreakoutsAsync(string symbol, string? catalystHint = null, CancellationToken ct = default);
    Task<IReadOnlyList<BreakoutLearningReportDto>> LearnFromDiscoveryUniverseAsync(CancellationToken ct = default);
    Task<DailyWinnersReportDto> AnalyzeDailyTopGainersAsync(CancellationToken ct = default);
    Task<DailyWinnersReportDto> GetDailyWinnersAsync(string? tradingDate = null, CancellationToken ct = default);
    Task<IReadOnlyList<DiscoveredPattern>> RunPatternDiscoveryAsync(CancellationToken ct = default);
    Task<SimilarPatternSearchResultDto> SearchSimilarPatternsAsync(string symbol, string? moveCategory = null, CancellationToken ct = default);
}
