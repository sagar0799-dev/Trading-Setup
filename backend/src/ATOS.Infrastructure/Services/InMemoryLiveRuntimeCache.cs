using System.Collections.Concurrent;
using System.Text.Json;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Thread-safe singleton holding high-frequency worker telemetry, live market quotes,
/// and cached control-plane state to keep serverless DBs (Azure SQL Free Tier) well under
/// monthly vCore-second caps while never serving fake or stale order/trade data.
/// </summary>
public sealed class InMemoryLiveRuntimeCache : ILiveRuntimeCache
{
    private readonly ConcurrentDictionary<string, BackgroundServiceHealth> _serviceHealths = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DataSourceStatus Status, double LatencyMs, DateTime LastUpdateUtc, int RequestsToday, string? LastError, string RecentLogsJson)> _dataSourceTelemetry = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MarketQuoteSnapshot> _quotes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTime FetchedAtUtc, IReadOnlyList<MarketCandle> Candles)> _candles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _seenNewsTitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _tradeScanSignal = new(0, 1);

    private readonly object _stateLock = new();
    private SystemSettings? _cachedSettings;
    private bool? _hasOpenPositions;
    private bool _hasPendingPatternDiscovery = true;
    private string? _lastPatternDiscoveryDateIst;
    private string? _lastMarketCloseDateIst;
    private DateTime _lastQuotesDbFlushUtc = DateTime.MinValue;

    public string? LastPatternDiscoveryDateIst
    {
        get { lock (_stateLock) return _lastPatternDiscoveryDateIst; }
    }

    public bool HasPendingPatternDiscovery
    {
        get { lock (_stateLock) return _hasPendingPatternDiscovery; }
    }

    public string? LastMarketCloseDateIst
    {
        get { lock (_stateLock) return _lastMarketCloseDateIst; }
        set { lock (_stateLock) _lastMarketCloseDateIst = value; }
    }

    public void NotifyEntitiesSaved(
        bool settingsChanged,
        bool positionsChanged,
        bool sessionChanged,
        bool marketMemoryChanged,
        bool newsChanged)
    {
        lock (_stateLock)
        {
            if (settingsChanged) _cachedSettings = null;
            if (positionsChanged) _hasOpenPositions = null;
            if (marketMemoryChanged) _hasPendingPatternDiscovery = true;
            _ = sessionChanged;
            _ = newsChanged;
        }
    }

    public void UpsertServiceHealth(string serviceName, string status, double durationMs, int restarts, string? error)
    {
        _serviceHealths.AddOrUpdate(
            serviceName,
            _ => new BackgroundServiceHealth
            {
                ServiceName = serviceName,
                Status = status,
                LastHeartbeatUtc = DateTime.UtcNow,
                LastCycleDurationMs = Math.Round(durationMs, 1),
                CyclesCompleted = 1,
                RestartCount = restarts,
                LastError = error,
                LastStatusMessage = error == null
                    ? $"Cycle #1 OK ({Math.Round(durationMs, 1)}ms)"
                    : $"Restarting (#{restarts}): {error}"
            },
            (_, existing) =>
            {
                var cycles = existing.CyclesCompleted + 1;
                var rounded = Math.Round(durationMs, 1);
                return new BackgroundServiceHealth
                {
                    Id = existing.Id,
                    ServiceName = serviceName,
                    Status = status,
                    LastHeartbeatUtc = DateTime.UtcNow,
                    LastCycleDurationMs = rounded,
                    CyclesCompleted = cycles,
                    RestartCount = restarts,
                    LastError = error,
                    LastStatusMessage = error == null
                        ? $"Cycle #{cycles} OK ({rounded}ms)"
                        : $"Restarting (#{restarts}): {error}"
                };
            });
    }

    public IReadOnlyList<BackgroundServiceHealth> GetServiceHealths() =>
        _serviceHealths.Values.OrderBy(s => s.ServiceName).ToList();

    public void UpsertDataSourceTelemetry(string sourceName, DataSourceStatus status, double latencyMs, string? error, string logLine)
    {
        _dataSourceTelemetry.AddOrUpdate(
            sourceName,
            _ => (status, Math.Round(latencyMs, 1), DateTime.UtcNow, 1, error, JsonSerializer.Serialize(new[] { logLine })),
            (_, prev) => (status, Math.Round(latencyMs, 1), DateTime.UtcNow, prev.RequestsToday + 1, error, JsonSerializer.Serialize(new[] { logLine })));
    }

    public void ApplyDataSourceTelemetry(IEnumerable<DataSourceState> rows)
    {
        foreach (var row in rows)
        {
            if (_dataSourceTelemetry.TryGetValue(row.SourceName, out var live))
            {
                row.Status = live.Status;
                row.LatencyMs = live.LatencyMs;
                row.LastUpdateUtc = live.LastUpdateUtc;
                row.RequestsToday = live.RequestsToday;
                row.LastError = live.LastError;
                row.RecentLogsJson = live.RecentLogsJson;
            }
        }
    }

    public void UpsertQuotes(IEnumerable<MarketQuoteSnapshot> quotes)
    {
        foreach (var q in quotes)
        {
            _quotes[q.Symbol.ToUpperInvariant()] = new MarketQuoteSnapshot
            {
                Id = q.Id,
                Symbol = q.Symbol,
                Exchange = q.Exchange,
                Ltp = q.Ltp,
                Open = q.Open,
                High = q.High,
                Low = q.Low,
                PreviousClose = q.PreviousClose,
                ChangePercent = q.ChangePercent,
                Volume = q.Volume,
                Vwap = q.Vwap,
                TotalBuyQuantity = q.TotalBuyQuantity,
                TotalSellQuantity = q.TotalSellQuantity,
                BidAskImbalance = q.BidAskImbalance,
                Trend = q.Trend,
                LatestDecision = q.LatestDecision,
                LatestConfidence = q.LatestConfidence,
                LatestAiScore = q.LatestAiScore,
                SuggestedEntry = q.SuggestedEntry,
                SuggestedStopLoss = q.SuggestedStopLoss,
                SuggestedTarget = q.SuggestedTarget,
                SuggestedQuantity = q.SuggestedQuantity,
                UpdatedAtUtc = q.UpdatedAtUtc
            };
        }
    }

    public IReadOnlyList<MarketQuoteSnapshot> GetQuotesSnapshot() =>
        _quotes.Values.OrderByDescending(q => q.LatestAiScore).ThenBy(q => q.Symbol).ToList();

    public int GetQuoteCount() => _quotes.Count;

    public SystemSettings? TryGetSettings()
    {
        lock (_stateLock) return _cachedSettings;
    }

    public void SetSettings(SystemSettings settings)
    {
        lock (_stateLock) _cachedSettings = settings;
    }

    public void InvalidateSettings()
    {
        lock (_stateLock) _cachedSettings = null;
    }

    public bool? TryGetHasOpenPositions()
    {
        lock (_stateLock) return _hasOpenPositions;
    }

    public void SetHasOpenPositions(bool hasOpenPositions)
    {
        lock (_stateLock) _hasOpenPositions = hasOpenPositions;
    }

    public void MarkPatternDiscoveryDone(string tradingDateIst)
    {
        lock (_stateLock)
        {
            _hasPendingPatternDiscovery = false;
            _lastPatternDiscoveryDateIst = tradingDateIst;
        }
    }

    public bool IsNewsTitleSeen(string title) =>
        !string.IsNullOrWhiteSpace(title) && _seenNewsTitles.ContainsKey(title.Trim());

    public void TrackNewsTitles(IEnumerable<string> titles)
    {
        if (_seenNewsTitles.Count > 400) _seenNewsTitles.Clear();
        foreach (var t in titles)
        {
            if (!string.IsNullOrWhiteSpace(t))
                _seenNewsTitles.TryAdd(t.Trim(), 0);
        }
    }

    public bool ShouldFlushQuotesToDb(int flushIntervalMinutes)
    {
        if (flushIntervalMinutes <= 0) return false;
        lock (_stateLock)
        {
            return (DateTime.UtcNow - _lastQuotesDbFlushUtc).TotalMinutes >= flushIntervalMinutes;
        }
    }

    public void MarkQuotesFlushedToDb()
    {
        lock (_stateLock) _lastQuotesDbFlushUtc = DateTime.UtcNow;
    }

    public IReadOnlyList<MarketCandle>? TryGetCandles(string symbol, string timeframe, int maxAgeSeconds)
    {
        if (maxAgeSeconds <= 0) return null;
        var key = $"{symbol.ToUpperInvariant()}:{timeframe}";
        if (_candles.TryGetValue(key, out var entry)
            && (DateTime.UtcNow - entry.FetchedAtUtc).TotalSeconds <= maxAgeSeconds
            && entry.Candles.Count > 0)
        {
            return entry.Candles;
        }
        return null;
    }

    public void UpsertCandles(string symbol, string timeframe, IReadOnlyList<MarketCandle> candles)
    {
        if (candles.Count == 0) return;
        var key = $"{symbol.ToUpperInvariant()}:{timeframe}";
        _candles[key] = (DateTime.UtcNow, candles.ToList());
    }

    public void InvalidateCandles(IEnumerable<string> symbols)
    {
        foreach (var sym in symbols.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var prefix = $"{sym.ToUpperInvariant()}:";
            foreach (var key in _candles.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _candles.TryRemove(key, out _);
            }
        }
    }

    public void RequestImmediateTradeScan()
    {
        if (_tradeScanSignal.CurrentCount == 0)
        {
            try { _tradeScanSignal.Release(); } catch (SemaphoreFullException) { }
        }
    }

    public async Task WaitForTradeScanSignalAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero) return;
        try { await _tradeScanSignal.WaitAsync(timeout, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    }
}
