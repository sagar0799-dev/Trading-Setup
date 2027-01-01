using System.Diagnostics;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Orchestrates real IMarketDataProvider and INewsProvider implementations via Dependency Injection.
/// Uses ILiveRuntimeCache for high-frequency quote ticks and telemetry while persisting durable snapshots,
/// OHLCV candles, and news in the configured database.
/// </summary>
public class MarketDataCollector : IMarketDataCollector
{
    private readonly IAtosDbContext _db;
    private readonly IEnumerable<IMarketDataProvider> _marketProviders;
    private readonly IEnumerable<INewsProvider> _newsProviders;
    private readonly IEventStreamPublisher _events;
    private readonly IMarketEventBus _eventBus;
    private readonly TradingDefaultsOptions _defaults;
    private readonly MonitoringOptions _monitoringOpts;
    private readonly ILiveRuntimeCache? _runtimeCache;
    private readonly ILogger<MarketDataCollector> _logger;

    public MarketDataCollector(
        IAtosDbContext db,
        IEnumerable<IMarketDataProvider> marketProviders,
        IEnumerable<INewsProvider> newsProviders,
        IEventStreamPublisher events,
        IMarketEventBus eventBus,
        IOptions<TradingDefaultsOptions> defaults,
        ILogger<MarketDataCollector> logger,
        IOptions<MonitoringOptions>? monitoringOpts = null,
        ILiveRuntimeCache? runtimeCache = null)
    {
        _db = db;
        _marketProviders = marketProviders.OrderBy(p => p.Priority).ToList();
        _newsProviders = newsProviders.ToList();
        _events = events;
        _eventBus = eventBus;
        _defaults = defaults.Value;
        _monitoringOpts = monitoringOpts?.Value ?? new MonitoringOptions();
        _runtimeCache = runtimeCache;
        _logger = logger;
    }

    public Task<IReadOnlyList<MarketQuoteSnapshot>> RefreshQuotesAsync(CancellationToken ct = default) =>
        RefreshQuotesAsync(persistToDb: !_monitoringOpts.KeepLiveTelemetryInMemory, ct);

    public async Task<IReadOnlyList<MarketQuoteSnapshot>> RefreshQuotesAsync(bool persistToDb, CancellationToken ct = default)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var settings = await GetCachedSettingsAsync(ct);
        var exchange = _defaults.DefaultExchange;

        var shouldWriteQuotesToDb = persistToDb
            || !_monitoringOpts.KeepLiveTelemetryInMemory
            || (_runtimeCache?.ShouldFlushQuotesToDb(_monitoringOpts.QuoteDbFlushIntervalMinutes) ?? false);

        List<MarketQuoteSnapshot> quotes;
        if (!shouldWriteQuotesToDb && _runtimeCache != null)
        {
            var cachedQuotes = _runtimeCache.GetQuotesSnapshot();
            quotes = cachedQuotes.Count > 0
                ? cachedQuotes.ToList()
                : await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
        }
        else
        {
            quotes = await _db.MarketQuotes.ToListAsync(ct);
        }

        var trackedSymbols = (settings?.TrackedSymbolsCsv ?? _defaults.TrackedSymbolsCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        var liveProviders = _marketProviders.Where(p => p.IsEnabled && p.SupportsLiveQuotes).ToList();
        var remainingSymbols = new List<string>(trackedSymbols);
        var updatedCount = 0;

        foreach (var provider in liveProviders)
        {
            if (remainingSymbols.Count == 0) break;

            var sw = Stopwatch.StartNew();
            var providerSuccesses = 0;
            var attemptedCount = remainingSymbols.Count;
            string? lastError = null;
            var resolvedThisProvider = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Prefer batch-quote call (e.g. Yahoo v7/finance/quote fetches all NSE stocks in 1 HTTP call)
            if (provider is IBatchMarketDataProvider batchProvider)
            {
                try
                {
                    var batch = await batchProvider.FetchQuotesBatchAsync(remainingSymbols, exchange, correlationId, ct);
                    foreach (var kv in batch)
                    {
                        var fetched = kv.Value;
                        await ApplyFetchedQuoteAsync(quotes, fetched, shouldWriteQuotesToDb, correlationId, ct);
                        resolvedThisProvider.Add(kv.Key);
                        providerSuccesses++;
                        updatedCount++;
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    _logger.LogWarning(ex, "[{CorrelationId}] Batch quote fetch failed for {Provider}", correlationId, provider.ProviderName);
                }
            }

            // 2. Fall back to per-symbol fetch only for symbols not resolved by batch
            foreach (var sym in remainingSymbols.Where(s => !resolvedThisProvider.Contains(s)).ToList())
            {
                try
                {
                    var fetched = await provider.FetchQuoteAsync(sym, exchange, correlationId, ct);
                    if (fetched == null) continue;

                    await ApplyFetchedQuoteAsync(quotes, fetched, shouldWriteQuotesToDb, correlationId, ct);
                    resolvedThisProvider.Add(sym);
                    providerSuccesses++;
                    updatedCount++;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    _logger.LogWarning(ex, "[{CorrelationId}] Provider {Provider} failed quoting {Symbol}", correlationId, provider.ProviderName, sym);
                }
            }

            remainingSymbols.RemoveAll(s => resolvedThisProvider.Contains(s));
            sw.Stop();
            await UpdateDataSourceTelemetryAsync(
                provider.ProviderName,
                providerSuccesses > 0 ? DataSourceStatus.Connected : DataSourceStatus.Degraded,
                sw.Elapsed.TotalMilliseconds,
                providerSuccesses > 0 ? null : (lastError ?? "No quotes returned"),
                $"[{DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes):HH:mm:ss}] [{correlationId}] Updated {providerSuccesses}/{attemptedCount} symbols",
                ct);

            if (remainingSymbols.Count == 0)
            {
                break; // All tracked symbols resolved
            }
        }

        _runtimeCache?.UpsertQuotes(quotes);

        if (quotes.Any(q => Math.Abs(q.ChangePercent) >= 1.0m || q.LatestAiScore >= 68m))
        {
            _runtimeCache?.RequestImmediateTradeScan();
        }

        if (shouldWriteQuotesToDb)
        {
            await _db.SaveChangesAsync(ct);
            _runtimeCache?.MarkQuotesFlushedToDb();
        }

        _logger.LogInformation("[{CorrelationId}] RefreshQuotesAsync finished: {UpdatedCount} quotes updated (dbWrite={DbWrite}).",
            correlationId, updatedCount, shouldWriteQuotesToDb);
        return quotes;
    }

    private async Task ApplyFetchedQuoteAsync(
        List<MarketQuoteSnapshot> quotes,
        MarketQuoteSnapshot fetched,
        bool shouldWriteQuotesToDb,
        string correlationId,
        CancellationToken ct)
    {
        var sym = fetched.Symbol.ToUpperInvariant();
        var existing = quotes.FirstOrDefault(q => q.Symbol == sym);
        if (existing == null)
        {
            if (shouldWriteQuotesToDb) _db.MarketQuotes.Add(fetched);
            quotes.Add(fetched);
            existing = fetched;
        }
        else
        {
            existing.Ltp = fetched.Ltp;
            existing.Open = fetched.Open > 0 ? fetched.Open : existing.Open;
            if (fetched.High > 0) existing.High = fetched.High;
            if (fetched.Low > 0) existing.Low = fetched.Low;
            existing.PreviousClose = fetched.PreviousClose > 0 ? fetched.PreviousClose : existing.PreviousClose;
            existing.ChangePercent = fetched.ChangePercent;
            if (fetched.Volume > 0) existing.Volume = fetched.Volume;
            if (fetched.Vwap > 0) existing.Vwap = fetched.Vwap;
            if (fetched.TotalBuyQuantity > 0) existing.TotalBuyQuantity = fetched.TotalBuyQuantity;
            if (fetched.TotalSellQuantity > 0) existing.TotalSellQuantity = fetched.TotalSellQuantity;
            if (fetched.BidAskImbalance != 0) existing.BidAskImbalance = fetched.BidAskImbalance;
            existing.Trend = fetched.Trend;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }

        await _events.BroadcastQuoteAsync(existing, ct);
        await _eventBus.PublishAsync(new MarketBusEvent(
            MarketEventType.MarketTick, existing.Symbol, DateTime.UtcNow, correlationId, existing), ct);
    }

    public async Task<IReadOnlyList<MarketCandle>> GetOrFetchHistoricalCandlesAsync(string symbol, string timeframe = "5m", int count = 120, CancellationToken ct = default)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var sym = symbol.ToUpperInvariant();
        var tf = string.IsNullOrWhiteSpace(timeframe) ? _defaults.DefaultTimeframe : timeframe;
        var limit = count > 0 ? count : _defaults.DefaultCandleLookbackCount;

        // 0. Fast path: return recently synced candles and overlay live LTP onto the active candle bar
        var cachedCandles = _runtimeCache?.TryGetCandles(sym, tf, _monitoringOpts.CandleCacheSeconds);
        if (cachedCandles is { Count: > 0 })
        {
            var result = cachedCandles.TakeLast(limit).ToList();
            var liveQuote = _runtimeCache?.GetQuotesSnapshot().FirstOrDefault(q => q.Symbol == sym);
            if (liveQuote is { Ltp: > 0 } && result.Count > 0)
            {
                var last = result[^1];
                result[^1] = new MarketCandle
                {
                    Symbol = last.Symbol,
                    Exchange = last.Exchange,
                    Timeframe = last.Timeframe,
                    TimestampUtc = last.TimestampUtc,
                    Open = last.Open,
                    High = Math.Max(last.High, liveQuote.Ltp),
                    Low = Math.Min(last.Low, liveQuote.Ltp),
                    Close = liveQuote.Ltp,
                    Volume = Math.Max(last.Volume, liveQuote.Volume > 0 && last.Volume == 0 ? liveQuote.Volume : last.Volume),
                    DeliveryPercent = last.DeliveryPercent,
                    Provider = last.Provider
                };
            }
            return result;
        }

        // 1. Attempt live fetch from configured historical providers (Yahoo Finance, TejHQ, etc.)
        foreach (var provider in _marketProviders.Where(p => p.IsEnabled && p.SupportsHistoricalCandles))
        {
            var sw = Stopwatch.StartNew();
            var fetched = await provider.FetchCandlesAsync(sym, tf, limit, correlationId, ct);
            sw.Stop();

            if (fetched.Count > 0)
            {
                var minTs = fetched.Min(c => c.TimestampUtc);
                var existingTimestamps = await _db.MarketCandles
                    .Where(c => c.Symbol == sym && c.Timeframe == tf && c.TimestampUtc >= minTs)
                    .Select(c => c.TimestampUtc)
                    .ToListAsync(ct);

                var existingSet = existingTimestamps.ToHashSet();
                var toInsert = fetched.Where(c => !existingSet.Contains(c.TimestampUtc)).ToList();
                if (toInsert.Count > 0)
                {
                    _db.MarketCandles.AddRange(toInsert);
                    await _db.SaveChangesAsync(ct);
                }

                await UpdateDataSourceTelemetryAsync(
                    provider.ProviderName,
                    DataSourceStatus.Connected,
                    sw.Elapsed.TotalMilliseconds,
                    null,
                    $"[{DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes):HH:mm:ss}] [{correlationId}] Synced {fetched.Count} {tf} bars for {sym}",
                    ct);
                break;
            }
        }

        // 2. Return persisted local DB bars (proprietary local dataset)
        var stored = await _db.MarketCandles
            .Where(c => c.Symbol == sym && c.Timeframe == tf)
            .OrderByDescending(c => c.TimestampUtc)
            .Take(limit)
            .ToListAsync(ct);

        var storedOrdered = stored.OrderBy(c => c.TimestampUtc).ToList();
        if (storedOrdered.Count > 0)
        {
            _runtimeCache?.UpsertCandles(sym, tf, storedOrdered);
        }
        return storedOrdered;
    }

    public async Task<IReadOnlyList<NewsArticle>> RefreshNewsAsync(CancellationToken ct = default)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var settings = await GetCachedSettingsAsync(ct);
        var symbols = (settings?.TrackedSymbolsCsv ?? _defaults.TrackedSymbolsCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var persistedAny = false;
        foreach (var provider in _newsProviders.Where(p => p.IsEnabled))
        {
            var sw = Stopwatch.StartNew();
            var fetched = await provider.FetchNewsAsync(symbols, correlationId, ct);
            sw.Stop();

            if (fetched.Count > 0)
            {
                // Skip DB reads/writes completely when all fetched news headlines are already known in memory
                var unseenCandidates = _runtimeCache == null
                    ? fetched.ToList()
                    : fetched.Where(a => !_runtimeCache.IsNewsTitleSeen(a.Title)).ToList();

                if (unseenCandidates.Count > 0)
                {
                    var recentTitles = await _db.NewsArticles
                        .OrderByDescending(n => n.PublishedAtUtc)
                        .Take(50)
                        .Select(n => n.Title)
                        .ToListAsync(ct);
                    _runtimeCache?.TrackNewsTitles(recentTitles);

                    var titleSet = recentTitles.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var newArticles = unseenCandidates.Where(a => !titleSet.Contains(a.Title)).ToList();
                    if (newArticles.Count > 0)
                    {
                        _db.NewsArticles.AddRange(newArticles);
                        await _db.SaveChangesAsync(ct);
                        _runtimeCache?.TrackNewsTitles(newArticles.Select(a => a.Title));
                        persistedAny = true;
                    }
                }

                await UpdateDataSourceTelemetryAsync(
                    provider.ProviderName,
                    DataSourceStatus.Connected,
                    sw.Elapsed.TotalMilliseconds,
                    null,
                    $"[{DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes):HH:mm:ss}] [{correlationId}] Fetched {fetched.Count} articles",
                    ct);
            }
        }

        if (!persistedAny && _monitoringOpts.KeepLiveTelemetryInMemory)
        {
            return Array.Empty<NewsArticle>();
        }

        return await _db.NewsArticles.OrderByDescending(n => n.PublishedAtUtc).Take(20).ToListAsync(ct);
    }

    private async Task<SystemSettings?> GetCachedSettingsAsync(CancellationToken ct)
    {
        if (_runtimeCache != null)
        {
            var cached = _runtimeCache.TryGetSettings();
            if (cached != null) return cached;
        }

        var settings = await _db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings != null) _runtimeCache?.SetSettings(settings);
        return settings;
    }

    private async Task UpdateDataSourceTelemetryAsync(string sourceName, DataSourceStatus status, double latencyMs, string? error, string logLine, CancellationToken ct)
    {
        _runtimeCache?.UpsertDataSourceTelemetry(sourceName, status, latencyMs, error, logLine);
        if (_monitoringOpts.KeepLiveTelemetryInMemory && _runtimeCache != null)
        {
            return;
        }

        var src = await _db.DataSourceStates.FirstOrDefaultAsync(d => d.SourceName == sourceName, ct);
        if (src == null) return;

        src.Status = status;
        src.LatencyMs = Math.Round(latencyMs, 1);
        src.LastUpdateUtc = DateTime.UtcNow;
        src.RequestsToday += 1;
        src.RateLimitRemaining = Math.Max(0, src.RateLimitRemaining - 1);
        src.LastError = error;
        src.RecentLogsJson = JsonSerializer.Serialize(new[] { logLine });
        await _db.SaveChangesAsync(ct);
    }
}
