using ATOS.Domain.Entities;
using ATOS.Domain.Enums;

namespace ATOS.Application.Interfaces;

/// <summary>
/// Thread-safe in-memory cache for high-frequency live ticks, worker heartbeats,
/// and state checks so serverless DBs (such as Azure SQL Free Tier) can auto-pause
/// between real trading/settings/EOD persistence events.
/// </summary>
public interface ILiveRuntimeCache
{
    void NotifyEntitiesSaved(
        bool settingsChanged,
        bool positionsChanged,
        bool sessionChanged,
        bool marketMemoryChanged,
        bool newsChanged);

    void UpsertServiceHealth(string serviceName, string status, double durationMs, int restarts, string? error);
    IReadOnlyList<BackgroundServiceHealth> GetServiceHealths();

    void UpsertDataSourceTelemetry(string sourceName, DataSourceStatus status, double latencyMs, string? error, string logLine);
    void ApplyDataSourceTelemetry(IEnumerable<DataSourceState> rows);

    void UpsertQuotes(IEnumerable<MarketQuoteSnapshot> quotes);
    IReadOnlyList<MarketQuoteSnapshot> GetQuotesSnapshot();
    int GetQuoteCount();

    SystemSettings? TryGetSettings();
    void SetSettings(SystemSettings settings);
    void InvalidateSettings();

    bool? TryGetHasOpenPositions();
    void SetHasOpenPositions(bool hasOpenPositions);

    bool HasPendingPatternDiscovery { get; }
    void MarkPatternDiscoveryDone(string tradingDateIst);
    string? LastPatternDiscoveryDateIst { get; }
    string? LastMarketCloseDateIst { get; set; }

    bool IsNewsTitleSeen(string title);
    void TrackNewsTitles(IEnumerable<string> titles);

    bool ShouldFlushQuotesToDb(int flushIntervalMinutes);
    void MarkQuotesFlushedToDb();

    IReadOnlyList<MarketCandle>? TryGetCandles(string symbol, string timeframe, int maxAgeSeconds);
    void UpsertCandles(string symbol, string timeframe, IReadOnlyList<MarketCandle> candles);
    void InvalidateCandles(IEnumerable<string> symbols);

    void RequestImmediateTradeScan();
    Task WaitForTradeScanSignalAsync(TimeSpan timeout, CancellationToken ct);
}
