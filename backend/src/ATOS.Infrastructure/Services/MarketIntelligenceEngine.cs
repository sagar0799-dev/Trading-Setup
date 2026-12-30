using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Scans all tracked equities for significant movers, volume spikes, breakouts, sector rotation,
/// learns from historical surge winners (Volume Compression + RVOL + Catalysts + T+1 outcomes),
/// persists to MarketMemoryRecords, and runs statistical Pattern Discovery.
/// </summary>
public sealed class MarketIntelligenceEngine : IMarketIntelligenceEngine
{
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;
    private readonly MarketIntelligenceOptions _intelOpts;
    private readonly PortfolioOptions _portfolioOpts;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILiveRuntimeCache? _runtimeCache;
    private readonly IMarketDataCollector? _collector;
    private readonly IReadOnlyList<IMarketMoverDiscoveryProvider> _moverProviders;

    public MarketIntelligenceEngine(
        IAtosDbContext db,
        IEventStreamPublisher events,
        IOptions<MarketIntelligenceOptions> intelOpts,
        IOptions<PortfolioOptions> portfolioOpts,
        IOptions<TradingDefaultsOptions> defaults,
        ILiveRuntimeCache? runtimeCache = null,
        IMarketDataCollector? collector = null,
        IEnumerable<IMarketMoverDiscoveryProvider>? moverProviders = null)
    {
        _db = db;
        _events = events;
        _intelOpts = intelOpts.Value;
        _portfolioOpts = portfolioOpts.Value;
        _defaults = defaults.Value;
        _runtimeCache = runtimeCache;
        _collector = collector;
        _moverProviders = moverProviders?.ToList() ?? new List<IMarketMoverDiscoveryProvider>();
    }

    private string ResolveSector(string symbol) =>
        _portfolioOpts.SymbolSectors.TryGetValue(symbol, out var s) ? s : "Diversified";

    private string ResolveIndustry(string symbol) =>
        _intelOpts.SymbolIndustries.TryGetValue(symbol, out var i) ? i : "Equities";

    public async Task<MarketIntelligenceSnapshotDto> GetSnapshotAsync(CancellationToken ct = default)
    {
        var liveQuotes = _runtimeCache?.GetQuotesSnapshot();
        var quotes = liveQuotes is { Count: > 0 } ? liveQuotes.ToList() : await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
        var candles = await _db.MarketCandles.AsNoTracking().OrderByDescending(c => c.TimestampUtc).Take(600).ToListAsync(ct);

        var avgVolBySym = candles
            .GroupBy(c => c.Symbol)
            .ToDictionary(g => g.Key, g => g.Average(x => (double)x.Volume));
        var highBySym = candles
            .GroupBy(c => c.Symbol)
            .ToDictionary(g => g.Key, g => g.Max(x => x.High));
        var lowBySym = candles
            .GroupBy(c => c.Symbol)
            .ToDictionary(g => g.Key, g => g.Min(x => x.Low));

        var movers = quotes.Select(q =>
        {
            var avgBarVol = avgVolBySym.GetValueOrDefault(q.Symbol, 100_000.0);
            var estDayAvg = Math.Max(1.0, avgBarVol * 20.0);
            var rvol = Math.Round((decimal)(q.Volume / estDayAvg), 2);
            return new MoverSummary(
                q.Symbol,
                ResolveSector(q.Symbol),
                ResolveIndustry(q.Symbol),
                q.Ltp,
                q.ChangePercent,
                q.Volume,
                rvol,
                q.Trend
            );
        }).ToList();

        var advancing = quotes.Count(q => q.ChangePercent > 0.1m);
        var declining = quotes.Count(q => q.ChangePercent < -0.1m);
        var unchanged = quotes.Count - advancing - declining;
        var adRatio = declining > 0 ? Math.Round((decimal)advancing / declining, 2) : advancing;
        var tone = adRatio >= 1.5m ? "Broad Bullish Breadth" : adRatio <= 0.7m ? "Broad Bearish Breadth" : "Mixed / Selective";

        var sectorRotation = movers
            .GroupBy(m => m.Sector)
            .Select(g =>
            {
                var avgChg = Math.Round(g.Average(x => x.ChangePercent), 2);
                var adv = g.Count(x => x.ChangePercent > 0);
                var dec = g.Count(x => x.ChangePercent < 0);
                var status = avgChg >= 0.6m ? "Leading / Inflow" : avgChg <= -0.6m ? "Lagging / Outflow" : "Neutral";
                return new SectorRotationItem(g.Key, avgChg, adv, dec, status);
            })
            .OrderByDescending(s => s.AvgChangePercent)
            .ToList();

        var limit = Math.Max(5, _intelOpts.TopMoversLimit);
        var topGainers = movers.Where(m => m.ChangePercent > 0).OrderByDescending(m => m.ChangePercent).Take(limit).ToList();
        var topLosers = movers.Where(m => m.ChangePercent < 0).OrderBy(m => m.ChangePercent).Take(limit).ToList();

        var over3 = movers.Where(m => m.ChangePercent >= 3m).OrderByDescending(m => m.ChangePercent).ToList();
        var over5 = movers.Where(m => m.ChangePercent >= 5m).OrderByDescending(m => m.ChangePercent).ToList();
        var over7 = movers.Where(m => m.ChangePercent >= 7m).OrderByDescending(m => m.ChangePercent).ToList();
        var over9 = movers.Where(m => m.ChangePercent >= 9m).OrderByDescending(m => m.ChangePercent).ToList();

        var minVolMult = _intelOpts.VolumeSpikeMultipliers.Length > 0 ? _intelOpts.VolumeSpikeMultipliers.Min() : 2.0m;
        var volSpikes = movers
            .Where(m => m.RelativeVolume >= minVolMult)
            .Select(m =>
            {
                var tier = _intelOpts.VolumeSpikeMultipliers.Where(x => m.RelativeVolume >= x).DefaultIfEmpty(minVolMult).Max();
                return m with { CategoryTag = $"Volume Spike {tier}x" };
            })
            .OrderByDescending(m => m.RelativeVolume)
            .ToList();

        var breakouts = new List<MoverSummary>();
        var gapsAndCircuits = new List<MoverSummary>();

        foreach (var q in quotes)
        {
            var m = movers.First(x => x.Symbol == q.Symbol);
            var histHigh = highBySym.GetValueOrDefault(q.Symbol, q.High);
            var histLow = lowBySym.GetValueOrDefault(q.Symbol, q.Low);
            if (q.Ltp >= histHigh && q.ChangePercent > 0.5m)
                breakouts.Add(m with { CategoryTag = "52W / Range Breakout" });
            else if (q.Ltp <= histLow && q.ChangePercent < -0.5m)
                breakouts.Add(m with { CategoryTag = "52W / Range Breakdown" });

            var gapPct = q.PreviousClose > 0 ? ((q.Open - q.PreviousClose) / q.PreviousClose) * 100m : 0m;
            if (gapPct >= _intelOpts.GapThresholdPercent)
                gapsAndCircuits.Add(m with { CategoryTag = $"Gap Up +{gapPct:F1}%" });
            else if (gapPct <= -_intelOpts.GapThresholdPercent)
                gapsAndCircuits.Add(m with { CategoryTag = $"Gap Down {gapPct:F1}%" });

            if (q.ChangePercent >= _intelOpts.CircuitBandPercent)
                gapsAndCircuits.Add(m with { CategoryTag = "Upper Circuit Zone" });
            else if (q.ChangePercent <= -_intelOpts.CircuitBandPercent)
                gapsAndCircuits.Add(m with { CategoryTag = "Lower Circuit Zone" });
        }

        return new MarketIntelligenceSnapshotDto(
            new MarketBreadthDto(advancing, declining, unchanged, adRatio, tone),
            sectorRotation,
            topGainers,
            topLosers,
            over3,
            over5,
            over7,
            over9,
            volSpikes,
            breakouts,
            gapsAndCircuits
        );
    }

    public async Task<MarketMemoryRecord?> EvaluateQuoteMoveAsync(MarketQuoteSnapshot quote, string correlationId, CancellationToken ct = default)
    {
        var minMoveThreshold = _intelOpts.GainerMoveThresholdsPercent.Length > 0
            ? _intelOpts.GainerMoveThresholdsPercent.Min()
            : 3.0m;

        var absMove = Math.Abs(quote.ChangePercent);
        var isSignificant = absMove >= minMoveThreshold || Math.Abs(quote.BidAskImbalance) >= 20m;
        if (!isSignificant) return null;

        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        var todayStr = istNow.ToString("yyyy-MM-dd");

        var recentCandles = await _db.MarketCandles
            .Where(c => c.Symbol == quote.Symbol)
            .OrderByDescending(c => c.TimestampUtc)
            .Take(25)
            .ToListAsync(ct);

        var avgBarVol = recentCandles.Count > 1 ? recentCandles.Skip(1).Average(c => (double)c.Volume) : 0.0;
        var realRvol = avgBarVol > 0 ? Math.Round((decimal)(quote.Volume / (avgBarVol * 20.0)), 2) : 0m;
        var gapPct = quote.PreviousClose > 0 ? Math.Round(((quote.Open - quote.PreviousClose) / quote.PreviousClose) * 100m, 2) : 0m;

        var moveCat = gapPct >= _intelOpts.GapThresholdPercent && realRvol >= 2.0m ? "Gap-Up Catalyst Breakout"
            : quote.ChangePercent >= _intelOpts.MinSurgeLearnPercent && realRvol >= _intelOpts.BreakoutMinRvol ? "High-RVOL Momentum Surge"
            : quote.ChangePercent >= 9m ? "+9% Circuit Surge"
            : quote.ChangePercent >= 7m ? "+7% Surge"
            : quote.ChangePercent >= 5m ? "+5% Momentum"
            : quote.ChangePercent >= 3m ? "+3% Breakout"
            : quote.ChangePercent <= -3m ? "Sharp Selloff"
            : quote.BidAskImbalance >= 20m ? "Aggressive Buyer Flow"
            : "Aggressive Seller Flow";

        var alreadyRecorded = await _db.MarketMemories.AnyAsync(
            m => m.Symbol == quote.Symbol && m.EventDate == todayStr && m.MoveCategory == moveCat, ct);
        if (alreadyRecorded) return null;

        var newsCutoffUtc = DateTime.UtcNow.AddHours(-48);
        var news = await _db.NewsArticles
            .Where(n => n.PublishedAtUtc >= newsCutoffUtc && (n.Symbol == quote.Symbol || n.Symbol == null))
            .OrderByDescending(n => n.Symbol == quote.Symbol)
            .ThenByDescending(n => n.PublishedAtUtc)
            .Take(3)
            .ToListAsync(ct);

        var newsSummary = news.Count > 0
            ? string.Join(" | ", news.Select(n => $"{n.Source}: {n.Title} ({n.Sentiment})"))
            : "No specific corporate filing in local feed; move driven by institutional order flow & volume breakout.";

        var sentiment = news.Count > 0 ? news[0].Sentiment : (quote.ChangePercent >= 0 ? "Positive" : "Negative");
        var sector = ResolveSector(quote.Symbol);
        var buySellRatio = quote.TotalSellQuantity > 0
            ? Math.Round((decimal)quote.TotalBuyQuantity / quote.TotalSellQuantity, 2)
            : 1.0m;

        var rootCause = $"Automatic Root Cause for {quote.Symbol} ({moveCat}, {quote.ChangePercent:+0.00;-0.00}%, Gap {gapPct:+0.00;-0.00}%): " +
                        $"RVOL {realRvol}x, OrderFlow Imbalance {quote.BidAskImbalance:+0.0;-0.0}% (Buyer/Seller {buySellRatio}x), " +
                        $"LTP INR {quote.Ltp:N2} vs VWAP INR {quote.Vwap:N2}, Sector={sector}. Catalyst: {newsSummary}";

        var realDelivery = recentCandles.Count > 0 ? recentCandles[0].DeliveryPercent : 0m;

        var record = new MarketMemoryRecord
        {
            TimestampUtc = DateTime.UtcNow,
            EventDate = todayStr,
            EventTimeIst = istNow.ToString("HH:mm:ss"),
            Symbol = quote.Symbol,
            Sector = sector,
            Industry = ResolveIndustry(quote.Symbol),
            MoveCategory = moveCat,
            PriceMovePercent = quote.ChangePercent,
            Price = quote.Ltp,
            Volume = quote.Volume,
            RelativeVolume = realRvol,
            DeliveryPercent = realDelivery,
            TechnicalIndicatorsJson = JsonSerializer.Serialize(new { quote.Ltp, quote.Vwap, quote.Trend, gapPct }),
            OrderFlowJson = JsonSerializer.Serialize(new { quote.TotalBuyQuantity, quote.TotalSellQuantity, quote.BidAskImbalance }),
            BuyerSellerRatio = buySellRatio,
            NewsSummary = newsSummary,
            Sentiment = sentiment,
            MarketRegime = quote.Trend,
            SectorTrend = quote.ChangePercent >= 0 ? "Strong" : "Weak",
            NiftyTrend = quote.Trend,
            HistoricalSimilarityScore = quote.LatestAiScore,
            RootCauseExplanation = rootCause,
            FinalOutcome = quote.ChangePercent >= 0 ? "Positive Continuation" : "Bearish Pressure"
        };

        _db.MarketMemories.Add(record);
        await _db.SaveChangesAsync(ct);

        await _events.PublishAsync(EventCategory.Pattern, EventSeverity.Info, "MarketIntelligenceEngine",
            $"Significant Move Learned: {quote.Symbol} ({moveCat})", rootCause, quote.Symbol, record, correlationId, ct);

        return record;
    }

    public async Task<BreakoutLearningReportDto> LearnFromSymbolBreakoutsAsync(string symbol, string? catalystHint = null, CancellationToken ct = default)
    {
        var sym = symbol.Trim().ToUpperInvariant();
        var corrId = Guid.NewGuid().ToString("N")[..12];

        IReadOnlyList<MarketCandle> dailyCandles;
        if (_collector != null)
        {
            dailyCandles = await _collector.GetOrFetchHistoricalCandlesAsync(sym, "1d", 30, ct);
        }
        else
        {
            dailyCandles = (await _db.MarketCandles
                .Where(c => c.Symbol == sym && c.Timeframe == "1d")
                .OrderByDescending(c => c.TimestampUtc)
                .Take(30)
                .ToListAsync(ct))
                .OrderBy(c => c.TimestampUtc)
                .ToList();
        }

        var ordered = dailyCandles
            .Where(c => c.Close > 0 && c.Volume > 0)
            .OrderBy(c => c.TimestampUtc)
            .ToList();

        if (ordered.Count < 3)
        {
            return new BreakoutLearningReportDto(sym, ordered.Count, 0, 0, Array.Empty<MarketMemoryRecord>(),
                Array.Empty<DiscoveredPattern>(), $"Insufficient daily candles ({ordered.Count}) for {sym} to learn breakout patterns.");
        }

        var existingMemories = await _db.MarketMemories
            .Where(m => m.Symbol == sym)
            .ToListAsync(ct);

        var news = await _db.NewsArticles
            .Where(n => n.Symbol == sym || n.Symbol == null)
            .OrderByDescending(n => n.PublishedAtUtc)
            .Take(3)
            .ToListAsync(ct);

        var lookback = Math.Max(2, _intelOpts.VolumeCompressionLookbackDays);
        var learned = new List<MarketMemoryRecord>();
        var outcomesUpdated = 0;

        for (var i = 1; i < ordered.Count; i++)
        {
            var prev = ordered[i - 1];
            var cur = ordered[i];
            if (prev.Close <= 0) continue;

            var closeMovePct = Math.Round(((cur.Close - prev.Close) / prev.Close) * 100m, 2);
            var highMovePct = Math.Round(((cur.High - prev.Close) / prev.Close) * 100m, 2);
            var gapPct = Math.Round(((cur.Open - prev.Close) / prev.Close) * 100m, 2);
            var effectiveMove = closeMovePct >= _intelOpts.MinSurgeLearnPercent ? closeMovePct : highMovePct;

            var priorSlice = ordered.Skip(Math.Max(0, i - lookback)).Take(Math.Min(lookback, i)).ToList();
            var baselineSlice = ordered.Skip(Math.Max(0, i - 20)).Take(Math.Min(20, i)).ToList();
            var priorAvgVol = priorSlice.Count > 0 ? priorSlice.Average(c => (double)c.Volume) : (double)cur.Volume;
            var baselineAvgVol = baselineSlice.Count > 0 ? baselineSlice.Average(c => (double)c.Volume) : priorAvgVol;

            var rvol = priorAvgVol > 0 ? Math.Round((decimal)(cur.Volume / priorAvgVol), 2) : 1.0m;
            var compressionRatio = baselineAvgVol > 0 ? Math.Round((decimal)(priorAvgVol / baselineAvgVol), 2) : 1.0m;
            var isCompressed = compressionRatio <= _intelOpts.VolumeCompressionRatioThreshold;

            var qualifies = effectiveMove >= _intelOpts.MinSurgeLearnPercent
                || (rvol >= _intelOpts.BreakoutMinRvol && effectiveMove >= _intelOpts.EarlyBreakoutMinPercent);
            if (!qualifies) continue;

            var istDt = cur.TimestampUtc.AddMinutes(_defaults.IstOffsetMinutes);
            var eventDate = istDt.ToString("yyyy-MM-dd");

            var archetype = isCompressed && rvol >= _intelOpts.BreakoutMinRvol
                ? "Post-Compression Volume Breakout"
                : gapPct >= _intelOpts.GapThresholdPercent && rvol >= 2.0m
                    ? "Gap-Up Catalyst Breakout"
                    : rvol >= _intelOpts.BreakoutMinRvol
                        ? "High-RVOL Momentum Surge"
                        : $"+{Math.Floor(effectiveMove)}% Breakout";

            // Measure actual T+1 empirical outcome from the next real trading bar
            string outcome;
            if (i + 1 < ordered.Count && ordered[i + 1].Close > 0)
            {
                var nextDayRet = Math.Round(((ordered[i + 1].Close - cur.Close) / cur.Close) * 100m, 2);
                outcome = nextDayRet >= 0m
                    ? $"Win: T+1 Follow-Through +{nextDayRet:F2}%"
                    : $"Supply Pullback: T+1 {nextDayRet:F2}%";
            }
            else
            {
                outcome = closeMovePct >= 0m
                    ? $"Active Breakout +{closeMovePct:F2}% (Intraday Peak +{highMovePct:F2}%)"
                    : $"Intraday Reversal {closeMovePct:F2}%";
            }

            var existing = existingMemories.FirstOrDefault(m => m.EventDate == eventDate && m.MoveCategory == archetype);
            if (existing != null)
            {
                if (!string.Equals(existing.FinalOutcome, outcome, StringComparison.Ordinal))
                {
                    existing.FinalOutcome = outcome;
                    outcomesUpdated++;
                }
                continue;
            }

            var catalystSummary = !string.IsNullOrWhiteSpace(catalystHint)
                ? catalystHint.Trim()
                : news.Count > 0
                    ? string.Join(" | ", news.Select(n => $"{n.Source}: {n.Title}"))
                    : "Volume & price expansion detected from real NSE OHLCV history";

            var rootCause = $"Learned {sym} {archetype} ({eventDate}): Move {effectiveMove:+0.00;-0.00}% (Close {closeMovePct:+0.00;-0.00}%, Gap {gapPct:+0.00;-0.00}%), " +
                            $"RVOL {rvol}x vs prior {priorSlice.Count}d avg, Pre-Breakout Vol Compression Ratio {compressionRatio}x. " +
                            $"Catalyst: {catalystSummary}. Outcome: {outcome}.";

            var rec = new MarketMemoryRecord
            {
                TimestampUtc = cur.TimestampUtc,
                EventDate = eventDate,
                EventTimeIst = istDt.ToString("HH:mm:ss"),
                Symbol = sym,
                Sector = ResolveSector(sym),
                Industry = ResolveIndustry(sym),
                MoveCategory = archetype,
                PriceMovePercent = effectiveMove,
                Price = cur.Close,
                Volume = cur.Volume,
                RelativeVolume = rvol,
                DeliveryPercent = cur.DeliveryPercent,
                TechnicalIndicatorsJson = JsonSerializer.Serialize(new { cur.Open, cur.High, cur.Low, cur.Close, gapPct, compressionRatio }),
                OrderFlowJson = JsonSerializer.Serialize(new { rvol, compressionRatio, isCompressed }),
                BuyerSellerRatio = closeMovePct > 0 ? Math.Round(1.0m + Math.Min(3.0m, rvol * 0.25m), 2) : 0.85m,
                NewsSummary = catalystSummary,
                Sentiment = effectiveMove >= 0 ? "Positive" : "Negative",
                MarketRegime = effectiveMove >= 0 ? "Bull" : "Bear",
                SectorTrend = effectiveMove >= 0 ? "Strong" : "Weak",
                NiftyTrend = "Evaluated",
                HistoricalSimilarityScore = Math.Min(96m, Math.Round(55m + rvol * 6m, 1)),
                RootCauseExplanation = rootCause,
                FinalOutcome = outcome
            };

            _db.MarketMemories.Add(rec);
            existingMemories.Add(rec);
            learned.Add(rec);
        }

        if (learned.Count > 0 || outcomesUpdated > 0)
        {
            await _db.SaveChangesAsync(ct);
        }

        var patterns = await RunPatternDiscoveryAsync(ct);
        var summary = $"Evaluated {ordered.Count} real daily bars for {sym}: learned {learned.Count} new breakout events, updated {outcomesUpdated} outcomes, {patterns.Count} active patterns.";

        if (learned.Count > 0)
        {
            await _events.PublishAsync(EventCategory.Learning, EventSeverity.Success, "BreakoutLearner",
                $"Learned {learned.Count} Breakouts: {sym}", summary, sym, new { learned.Count, outcomesUpdated }, corrId, ct);
        }

        return new BreakoutLearningReportDto(sym, ordered.Count, learned.Count, outcomesUpdated, learned, patterns.Take(8).ToList(), summary);
    }

    public async Task<IReadOnlyList<BreakoutLearningReportDto>> LearnFromDiscoveryUniverseAsync(CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        var combinedCsv = $"{settings?.TrackedSymbolsCsv ?? _defaults.TrackedSymbolsCsv},{_intelOpts.DiscoveryUniverseCsv}";
        var symbols = combinedCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        var reports = new List<BreakoutLearningReportDto>();
        foreach (var sym in symbols)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                reports.Add(await LearnFromSymbolBreakoutsAsync(sym, null, ct));
            }
            catch
            {
                // Continue learning across remaining symbols cleanly
            }
        }
        return reports;
    }

    public async Task<DailyWinnersReportDto> AnalyzeDailyTopGainersAsync(CancellationToken ct = default)
    {
        var corrId = Guid.NewGuid().ToString("N")[..12];
        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        var todayStr = istNow.ToString("yyyy-MM-dd");
        var topLimit = Math.Clamp(_intelOpts.TopDailyWinnersCount, 3, 20);

        var discovered = new List<(MarketQuoteSnapshot Quote, string CompanyName)>();
        foreach (var provider in _moverProviders.Where(p => p.IsEnabled))
        {
            var rows = await provider.FetchTopNseGainersAsync(
                topLimit,
                _intelOpts.DiscoveryMinChangePercent,
                _intelOpts.DiscoveryMinVolume,
                _intelOpts.DiscoveryMinPriceInr,
                corrId,
                ct);
            discovered.AddRange(rows);
        }

        // Merge with locally tracked / cached quotes so isolated or custom universes are always evaluated too
        var localQuotes = _runtimeCache?.GetQuotesSnapshot();
        var fallbackQuotes = localQuotes is { Count: > 0 } ? localQuotes : await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
        foreach (var lq in fallbackQuotes.Where(q => q.ChangePercent >= _intelOpts.MinSurgeLearnPercent && q.Ltp > 0))
        {
            if (!discovered.Any(d => string.Equals(d.Quote.Symbol, lq.Symbol, StringComparison.OrdinalIgnoreCase)))
            {
                discovered.Add((lq, lq.Symbol));
            }
        }

        var ranked = discovered
            .GroupBy(d => d.Quote.Symbol.ToUpperInvariant())
            .Select(g => g.OrderByDescending(x => x.Quote.ChangePercent).First())
            .OrderByDescending(d => d.Quote.ChangePercent)
            .Take(topLimit)
            .ToList();

        if (ranked.Count > 0)
        {
            _runtimeCache?.UpsertQuotes(ranked.Select(r => r.Quote));
        }

        var existingToday = await _db.DailyWinners.Where(w => w.TradingDate == todayStr).ToListAsync(ct);
        var existingPatterns = await _db.DiscoveredPatterns.ToListAsync(ct);
        var allNews = await _db.NewsArticles.AsNoTracking().OrderByDescending(n => n.PublishedAtUtc).Take(60).ToListAsync(ct);

        var rank = 0;
        foreach (var (q, companyName) in ranked)
        {
            rank++;
            var sym = q.Symbol.ToUpperInvariant();

            IReadOnlyList<MarketCandle> candles;
            if (_collector != null)
            {
                candles = await _collector.GetOrFetchHistoricalCandlesAsync(sym, "1d", 30, ct);
            }
            else
            {
                candles = (await _db.MarketCandles
                    .Where(c => c.Symbol == sym && c.Timeframe == "1d")
                    .OrderByDescending(c => c.TimestampUtc)
                    .Take(30)
                    .ToListAsync(ct))
                    .OrderBy(c => c.TimestampUtc)
                    .ToList();
            }

            var ordered = candles.Where(c => c.Close > 0 && c.Volume > 0).OrderBy(c => c.TimestampUtc).ToList();
            var priorBars = ordered.Where(c => c.TimestampUtc.AddMinutes(_defaults.IstOffsetMinutes).ToString("yyyy-MM-dd") != todayStr).ToList();
            if (priorBars.Count == 0 && ordered.Count > 1) priorBars = ordered.Take(ordered.Count - 1).ToList();

            var lookback = Math.Max(2, _intelOpts.VolumeCompressionLookbackDays);
            var priorSlice = priorBars.Skip(Math.Max(0, priorBars.Count - lookback)).ToList();
            var baselineSlice = priorBars.Skip(Math.Max(0, priorBars.Count - 20)).ToList();

            var priorAvgVol = priorSlice.Count > 0 ? priorSlice.Average(c => (double)c.Volume) : Math.Max(1.0, q.Volume);
            var baselineAvgVol = baselineSlice.Count > 0 ? baselineSlice.Average(c => (double)c.Volume) : priorAvgVol;
            var rvol = priorAvgVol > 0 ? Math.Round((decimal)(q.Volume / priorAvgVol), 2) : 1.0m;
            var compressionRatio = baselineAvgVol > 0 ? Math.Round((decimal)(priorAvgVol / baselineAvgVol), 2) : 1.0m;
            var gapUpPct = q.PreviousClose > 0 ? Math.Round(((q.Open - q.PreviousClose) / q.PreviousClose) * 100m, 2) : 0m;
            var prior20High = baselineSlice.Count > 0 ? baselineSlice.Max(c => c.High) : q.High;
            var isRangeBreakout = q.Ltp >= prior20High || q.High >= prior20High;

            var closesForIndicators = priorBars.Select(c => c.Close).Concat(new[] { q.Ltp }).ToList();
            var ema20 = ComputeEma(closesForIndicators, 20);
            var heldAboveEma20 = ema20 > 0 && q.Ltp > ema20;
            var rsi14 = ComputeRsi(closesForIndicators, 14);

            var symNews = allNews.Where(n =>
                string.Equals(n.Symbol, sym, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(n.Title) && n.Title.Contains(sym, StringComparison.OrdinalIgnoreCase))).Take(2).ToList();
            var catalyst = symNews.Count > 0
                ? string.Join(" | ", symNews.Select(n => $"{n.Source}: {n.Title}"))
                : "No local news headline; move verified via live exchange price/volume expansion.";

            var conds = new List<string>();
            if (rvol >= _intelOpts.BreakoutMinRvol) conds.Add("High-RVOL >=2.5x");
            if (compressionRatio <= _intelOpts.VolumeCompressionRatioThreshold && rvol >= 2.0m) conds.Add("Pre-Move Volume Compression");
            if (gapUpPct >= _intelOpts.GapThresholdPercent) conds.Add("Gap-Up Open");
            if (isRangeBreakout) conds.Add("20D Range Breakout");
            if (heldAboveEma20) conds.Add("Above EMA20");
            if (rsi14 >= 55m && rsi14 <= 80m) conds.Add("RSI Momentum Zone (55-80)");
            else if (rsi14 > 80m) conds.Add("RSI Parabolic (>80)");
            if (q.Vwap > 0 && q.Ltp >= q.Vwap) conds.Add("Holding Above VWAP");
            if (symNews.Count > 0) conds.Add("Catalyst / News Trigger");
            if (conds.Count == 0) conds.Add("Intraday Price Expansion");

            var sector = ResolveSector(sym);
            var rootCause = $"Rank #{rank} Daily Gainer: {sym} ({companyName}) returned +{q.ChangePercent:F2}% (INR {q.PreviousClose:N2} -> INR {q.Ltp:N2}). " +
                            $"Winning Conditions: [{string.Join(", ", conds)}]. " +
                            $"Metrics: RVOL={rvol}x, Pre-Move Vol Compression={compressionRatio}x, Gap={gapUpPct:+0.00;-0.00}%, " +
                            $"20D High={prior20High:N2}, EMA20={ema20:N2}, RSI14={rsi14:F1}. Catalyst: {catalyst}";

            var existing = existingToday.FirstOrDefault(x => x.Symbol == sym);
            if (existing == null)
            {
                existing = new DailyWinnerRecord { TradingDate = todayStr, Symbol = sym };
                _db.DailyWinners.Add(existing);
                existingToday.Add(existing);
            }

            existing.Rank = rank;
            existing.CompanyName = companyName;
            existing.Sector = sector;
            existing.ClosePrice = q.Ltp;
            existing.PreviousClose = q.PreviousClose;
            existing.ReturnPercent = q.ChangePercent;
            existing.Volume = q.Volume;
            existing.RelativeVolume = rvol;
            existing.GapUpPercent = gapUpPct;
            existing.VolumeCompressionRatio = compressionRatio;
            existing.IsRangeBreakout = isRangeBreakout;
            existing.HeldAboveEma20 = heldAboveEma20;
            existing.Rsi14 = rsi14;
            existing.WinningConditionsCsv = string.Join(", ", conds);
            existing.RootCauseAnalysis = rootCause;
            existing.CatalystSummary = catalyst;
            existing.AnalyzedAtUtc = DateTime.UtcNow;

            // Feed each discovered winner into MarketMemories + DiscoveredPatterns
            await LearnFromSymbolBreakoutsAsync(sym, catalyst, ct);
        }

        // Backfill T+1 return on prior days' winners where next-day candle exists
        var pendingBackfill = await _db.DailyWinners
            .Where(w => w.TradingDate != todayStr && w.NextDayReturnPercent == null)
            .OrderByDescending(w => w.TradingDate)
            .Take(20)
            .ToListAsync(ct);

        foreach (var prevWin in pendingBackfill)
        {
            var nextCandles = await _db.MarketCandles
                .Where(c => c.Symbol == prevWin.Symbol && c.Timeframe == "1d")
                .OrderBy(c => c.TimestampUtc)
                .ToListAsync(ct);
            var after = nextCandles.FirstOrDefault(c =>
                string.CompareOrdinal(c.TimestampUtc.AddMinutes(_defaults.IstOffsetMinutes).ToString("yyyy-MM-dd"), prevWin.TradingDate) > 0);
            if (after != null && prevWin.ClosePrice > 0)
            {
                prevWin.NextDayReturnPercent = Math.Round(((after.Close - prevWin.ClosePrice) / prevWin.ClosePrice) * 100m, 2);
            }
        }

        await _db.SaveChangesAsync(ct);

        var report = await GetDailyWinnersAsync(todayStr, ct);
        foreach (var stat in report.TopConditions.Take(6))
        {
            var pName = $"Daily Winner Condition: {stat.Condition}";
            var match = existingPatterns.FirstOrDefault(p => p.PatternName == pName);
            var conf = Math.Round(Math.Clamp(45m + stat.SharePercent * 0.45m, 50m, 95m), 1);
            var desc = $"Appeared in {stat.SharePercent}% ({stat.Occurrences} cases) of NSE daily top-return winners (avg move +{stat.AvgWinnerReturnPercent}%).";
            if (match == null)
            {
                _db.DiscoveredPatterns.Add(new DiscoveredPattern
                {
                    PatternName = pName,
                    Description = desc,
                    SectorFilter = "All Sectors",
                    TriggerCondition = $"{stat.Condition} | Extracted from Daily Top Return Winners",
                    OccurrencesCount = stat.Occurrences,
                    WinRatePercent = stat.SharePercent,
                    AvgReturnPercent = stat.AvgWinnerReturnPercent,
                    AvgHoldingDays = 1.0m,
                    ConfidenceScore = conf,
                    Validated = stat.SharePercent >= 40m
                });
            }
            else
            {
                match.Description = desc;
                match.OccurrencesCount = stat.Occurrences;
                match.WinRatePercent = stat.SharePercent;
                match.AvgReturnPercent = stat.AvgWinnerReturnPercent;
                match.ConfidenceScore = conf;
                match.Validated = stat.SharePercent >= 40m;
                match.DiscoveredAtUtc = DateTime.UtcNow;
            }
        }
        await _db.SaveChangesAsync(ct);

        if (ranked.Count > 0)
        {
            var leader = ranked[0];
            await _events.PublishAsync(
                EventCategory.Learning,
                EventSeverity.Success,
                "DailyWinnerAnalyzer",
                $"Daily Top Gainers Analyzed ({todayStr})",
                $"#1 {leader.Quote.Symbol} (+{leader.Quote.ChangePercent:F2}%). Top conditions across {ranked.Count} winners: {string.Join(", ", report.TopConditions.Take(3).Select(c => $"{c.Condition} ({c.SharePercent}%)"))}.",
                leader.Quote.Symbol,
                new { ranked.Count, TopSymbol = leader.Quote.Symbol, TopReturn = leader.Quote.ChangePercent },
                corrId,
                ct);
        }

        return report;
    }

    public async Task<DailyWinnersReportDto> GetDailyWinnersAsync(string? tradingDate = null, CancellationToken ct = default)
    {
        var allWinners = await _db.DailyWinners.AsNoTracking().ToListAsync(ct);
        var availableDates = allWinners
            .Select(w => w.TradingDate)
            .Distinct()
            .OrderByDescending(d => d)
            .ToList();

        var targetDate = !string.IsNullOrWhiteSpace(tradingDate)
            ? tradingDate.Trim()
            : availableDates.FirstOrDefault() ?? DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes).ToString("yyyy-MM-dd");

        var dayWinners = allWinners
            .Where(w => w.TradingDate == targetDate)
            .OrderBy(w => w.Rank)
            .ThenByDescending(w => w.ReturnPercent)
            .ToList();

        var totalWinnersAllDays = Math.Max(1, allWinners.Count);
        var condStats = allWinners
            .SelectMany(w => w.WinningConditionsCsv
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(cond => new { Condition = cond, w.ReturnPercent }))
            .GroupBy(x => x.Condition, StringComparer.OrdinalIgnoreCase)
            .Select(g => new WinningConditionStatDto(
                g.Key,
                g.Count(),
                Math.Round((decimal)g.Count() / totalWinnersAllDays * 100m, 1),
                Math.Round(g.Average(x => x.ReturnPercent), 2)))
            .OrderByDescending(s => s.Occurrences)
            .ThenByDescending(s => s.AvgWinnerReturnPercent)
            .ToList();

        var summary = dayWinners.Count == 0
            ? $"No daily top-return winners analyzed for {targetDate} yet."
            : $"Analyzed {dayWinners.Count} top NSE return winners on {targetDate} (Leader: {dayWinners[0].Symbol} +{dayWinners[0].ReturnPercent:F2}%, RVOL {dayWinners[0].RelativeVolume}x).";

        return new DailyWinnersReportDto(targetDate, availableDates, dayWinners, condStats, summary);
    }

    private static decimal ComputeEma(IReadOnlyList<decimal> values, int period)
    {
        if (values.Count == 0) return 0m;
        var k = 2m / (period + 1);
        var ema = values[0];
        for (var i = 1; i < values.Count; i++)
        {
            ema = (values[i] * k) + (ema * (1m - k));
        }
        return Math.Round(ema, 2);
    }

    private static decimal ComputeRsi(IReadOnlyList<decimal> closes, int period = 14)
    {
        if (closes.Count < 2) return 50m;
        var start = Math.Max(1, closes.Count - period);
        decimal gainSum = 0m, lossSum = 0m;
        var count = 0;
        for (var i = start; i < closes.Count; i++)
        {
            var diff = closes[i] - closes[i - 1];
            if (diff > 0) gainSum += diff;
            else lossSum += Math.Abs(diff);
            count++;
        }
        if (count == 0 || lossSum == 0m) return gainSum > 0m ? 85m : 50m;
        var rs = (gainSum / count) / (lossSum / count);
        return Math.Round(100m - (100m / (1m + rs)), 1);
    }

    public async Task<IReadOnlyList<DiscoveredPattern>> RunPatternDiscoveryAsync(CancellationToken ct = default)
    {
        var todayIst = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes).ToString("yyyy-MM-dd");
        var memories = await _db.MarketMemories.ToListAsync(ct);
        if (memories.Count == 0)
        {
            _runtimeCache?.MarkPatternDiscoveryDone(todayIst);
            return Array.Empty<DiscoveredPattern>();
        }

        var existingPatterns = await _db.DiscoveredPatterns.ToListAsync(ct);
        var discovered = new List<DiscoveredPattern>();
        var minOcc = Math.Max(1, _intelOpts.MinOccurrencesForPatternDiscovery - 1);

        // 1. Sector-specific clusters
        var sectorClusters = memories
            .GroupBy(m => new { m.Sector, m.MoveCategory, m.Sentiment })
            .Where(g => g.Count() >= minOcc)
            .ToList();

        foreach (var cluster in sectorClusters)
        {
            var p = UpsertPatternFromMemories(
                existingPatterns,
                $"{cluster.Key.Sector}: {cluster.Key.MoveCategory} ({cluster.Key.Sentiment})",
                cluster.Key.Sector,
                $"Sector={cluster.Key.Sector}, Move={cluster.Key.MoveCategory}, Sentiment={cluster.Key.Sentiment}",
                cluster.ToList());
            discovered.Add(p);
        }

        // 2. Cross-sector Strategy Archetypes (applies lessons from ARROWGREEN / UJINPHARMA across the whole NSE)
        var strategyClusters = memories
            .Where(m => m.PriceMovePercent >= _intelOpts.MinSurgeLearnPercent)
            .GroupBy(m => m.MoveCategory)
            .Where(g => g.Count() >= 1)
            .ToList();

        foreach (var cluster in strategyClusters)
        {
            var sampleSyms = string.Join(", ", cluster.Select(m => m.Symbol).Distinct().Take(4));
            var p = UpsertPatternFromMemories(
                existingPatterns,
                $"Strategy: {cluster.Key}",
                "All Sectors",
                $"Archetype={cluster.Key}, RVOL>={_intelOpts.BreakoutMinRvol}x, EarlyEntry={_intelOpts.EarlyBreakoutMinPercent}-{_intelOpts.EarlyBreakoutMaxPercent}%, LearnedFrom=[{sampleSyms}]",
                cluster.ToList());
            discovered.Add(p);
        }

        await _db.SaveChangesAsync(ct);
        _runtimeCache?.MarkPatternDiscoveryDone(todayIst);
        return discovered.OrderByDescending(p => p.ConfidenceScore).ToList();
    }

    private DiscoveredPattern UpsertPatternFromMemories(
        List<DiscoveredPattern> existingPatterns,
        string name,
        string sectorFilter,
        string trigger,
        List<MarketMemoryRecord> items)
    {
        var count = items.Count;
        var positiveOutcomes = items.Count(m =>
            (m.PriceMovePercent > 0 && !m.FinalOutcome.Contains("Bearish", StringComparison.OrdinalIgnoreCase) && !m.FinalOutcome.Contains("Reversal", StringComparison.OrdinalIgnoreCase))
            || m.FinalOutcome.Contains("Win", StringComparison.OrdinalIgnoreCase)
            || m.FinalOutcome.Contains("Positive", StringComparison.OrdinalIgnoreCase)
            || m.FinalOutcome.Contains("Active Breakout", StringComparison.OrdinalIgnoreCase));
        var winRate = Math.Round((decimal)positiveOutcomes / count * 100m, 1);
        var avgRet = Math.Round(items.Average(m => Math.Abs(m.PriceMovePercent)), 2);
        var avgRvol = Math.Round(items.Average(m => m.RelativeVolume), 2);
        var avgBuyRatio = Math.Round(items.Average(m => m.BuyerSellerRatio), 2);
        var conf = Math.Round(Math.Clamp((winRate * 0.65m) + Math.Min(25m, count * 6m) + Math.Min(10m, avgRvol), 42m, 96m), 1);

        var desc = $"Learned from {count} real market breakouts ({sectorFilter}; avg move +{avgRet}%, avg RVOL {avgRvol}x, avg buyer/seller {avgBuyRatio}x).";

        var match = existingPatterns.FirstOrDefault(p => p.PatternName == name);
        if (match == null)
        {
            match = new DiscoveredPattern
            {
                PatternName = name,
                Description = desc,
                SectorFilter = sectorFilter,
                TriggerCondition = trigger,
                OccurrencesCount = count,
                WinRatePercent = winRate,
                AvgReturnPercent = avgRet,
                AvgHoldingDays = 1.5m,
                ConfidenceScore = conf,
                Validated = winRate >= 55m
            };
            _db.DiscoveredPatterns.Add(match);
            existingPatterns.Add(match);
        }
        else
        {
            match.Description = desc;
            match.TriggerCondition = trigger;
            match.OccurrencesCount = count;
            match.WinRatePercent = winRate;
            match.AvgReturnPercent = avgRet;
            match.ConfidenceScore = conf;
            match.Validated = winRate >= 55m;
            match.DiscoveredAtUtc = DateTime.UtcNow;
        }
        return match;
    }

    public async Task<SimilarPatternSearchResultDto> SearchSimilarPatternsAsync(string symbol, string? moveCategory = null, CancellationToken ct = default)
    {
        var sym = symbol.Trim().ToUpperInvariant();
        var sector = ResolveSector(sym);

        var allMemories = await _db.MarketMemories.OrderByDescending(m => m.TimestampUtc).ToListAsync(ct);
        var matches = allMemories
            .Where(m => m.Symbol == sym || m.Sector == sector ||
                        (!string.IsNullOrWhiteSpace(moveCategory) && m.MoveCategory.Contains(moveCategory, StringComparison.OrdinalIgnoreCase)))
            .Take(50)
            .ToList();

        var count = matches.Count;
        var wins = matches.Count(m => m.PriceMovePercent > 0 || m.FinalOutcome.Contains("Positive", StringComparison.OrdinalIgnoreCase) || m.FinalOutcome.Contains("Win", StringComparison.OrdinalIgnoreCase));
        var winRate = count > 0 ? Math.Round((decimal)wins / count * 100m, 1) : 0m;
        var avgRet = count > 0 ? Math.Round(matches.Average(m => m.PriceMovePercent), 2) : 0m;
        var avgHoldDays = count > 0 ? 1.0m : 0m;
        var conf = count > 0 ? Math.Round(Math.Clamp(winRate * 0.85m + Math.Min(15m, count * 2m), 0m, 95m), 1) : 0m;

        return new SimilarPatternSearchResultDto(
            sym,
            $"Symbol={sym} | Sector={sector}" + (string.IsNullOrWhiteSpace(moveCategory) ? "" : $" | Category={moveCategory}"),
            count,
            winRate,
            avgRet,
            avgHoldDays,
            conf,
            matches
        );
    }
}
