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
/// Persists all fetched market quotes, OHLCV candles, and news in the local proprietary database.
/// </summary>
public class MarketDataCollector : IMarketDataCollector
{
    private readonly IAtosDbContext _db;
    private readonly IEnumerable<IMarketDataProvider> _marketProviders;
    private readonly IEnumerable<INewsProvider> _newsProviders;
    private readonly IEventStreamPublisher _events;
    private readonly IMarketEventBus _eventBus;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILogger<MarketDataCollector> _logger;

    public MarketDataCollector(
        IAtosDbContext db,
        IEnumerable<IMarketDataProvider> marketProviders,
        IEnumerable<INewsProvider> newsProviders,
        IEventStreamPublisher events,
        IMarketEventBus eventBus,
        IOptions<TradingDefaultsOptions> defaults,
        ILogger<MarketDataCollector> logger)
    {
        _db = db;
        _marketProviders = marketProviders.OrderBy(p => p.Priority).ToList();
        _newsProviders = newsProviders.ToList();
        _events = events;
        _eventBus = eventBus;
        _defaults = defaults.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<MarketQuoteSnapshot>> RefreshQuotesAsync(CancellationToken ct = default)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        var exchange = _defaults.DefaultExchange;
        var quotes = await _db.MarketQuotes.ToListAsync(ct);

        var trackedSymbols = (settings?.TrackedSymbolsCsv ?? _defaults.TrackedSymbolsCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        var liveProviders = _marketProviders.Where(p => p.IsEnabled && p.SupportsLiveQuotes).ToList();
        var updatedCount = 0;

        foreach (var provider in liveProviders)
        {
            var sw = Stopwatch.StartNew();
            var providerSuccesses = 0;
            string? lastError = null;

            foreach (var sym in trackedSymbols)
            {
                try
                {
                    var fetched = await provider.FetchQuoteAsync(sym, exchange, correlationId, ct);
                    if (fetched == null) continue;

                    var existing = quotes.FirstOrDefault(q => q.Symbol == sym);
                    if (existing == null)
                    {
                        _db.MarketQuotes.Add(fetched);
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
                    providerSuccesses++;
                    updatedCount++;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    _logger.LogWarning(ex, "[{CorrelationId}] Provider {Provider} failed quoting {Symbol}", correlationId, provider.ProviderName, sym);
                }
            }

            sw.Stop();
            await UpdateDataSourceTelemetryAsync(
                provider.ProviderName,
                providerSuccesses > 0 ? DataSourceStatus.Connected : DataSourceStatus.Degraded,
                sw.Elapsed.TotalMilliseconds,
                providerSuccesses > 0 ? null : (lastError ?? "No quotes returned"),
                $"[{DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes):HH:mm:ss}] [{correlationId}] Updated {providerSuccesses}/{trackedSymbols.Count} symbols",
                ct);

            if (providerSuccesses == trackedSymbols.Count)
            {
                break; // Primary provider succeeded for all tracked symbols
            }
        }

        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("[{CorrelationId}] RefreshQuotesAsync finished: {UpdatedCount} quotes updated across providers.", correlationId, updatedCount);
        return quotes;
    }

    public async Task<IReadOnlyList<MarketCandle>> GetOrFetchHistoricalCandlesAsync(string symbol, string timeframe = "5m", int count = 120, CancellationToken ct = default)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var sym = symbol.ToUpperInvariant();
        var tf = string.IsNullOrWhiteSpace(timeframe) ? _defaults.DefaultTimeframe : timeframe;
        var limit = count > 0 ? count : _defaults.DefaultCandleLookbackCount;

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

        return stored.OrderBy(c => c.TimestampUtc).ToList();
    }

    public async Task<IReadOnlyList<NewsArticle>> RefreshNewsAsync(CancellationToken ct = default)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        var symbols = (settings?.TrackedSymbolsCsv ?? _defaults.TrackedSymbolsCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        foreach (var provider in _newsProviders.Where(p => p.IsEnabled))
        {
            var sw = Stopwatch.StartNew();
            var fetched = await provider.FetchNewsAsync(symbols, correlationId, ct);
            sw.Stop();

            if (fetched.Count > 0)
            {
                var recentTitles = await _db.NewsArticles
                    .OrderByDescending(n => n.PublishedAtUtc)
                    .Take(50)
                    .Select(n => n.Title)
                    .ToListAsync(ct);
                var titleSet = recentTitles.ToHashSet(StringComparer.OrdinalIgnoreCase);

                var newArticles = fetched.Where(a => !titleSet.Contains(a.Title)).ToList();
                if (newArticles.Count > 0)
                {
                    _db.NewsArticles.AddRange(newArticles);
                    await _db.SaveChangesAsync(ct);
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

        return await _db.NewsArticles.OrderByDescending(n => n.PublishedAtUtc).Take(20).ToListAsync(ct);
    }

    private async Task UpdateDataSourceTelemetryAsync(string sourceName, DataSourceStatus status, double latencyMs, string? error, string logLine, CancellationToken ct)
    {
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
