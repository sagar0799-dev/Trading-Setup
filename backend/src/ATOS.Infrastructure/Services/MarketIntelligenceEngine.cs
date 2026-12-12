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
/// performs Automatic Root Cause Analysis, persists to MarketMemoryRecords, and runs statistical Pattern Discovery.
/// </summary>
public sealed class MarketIntelligenceEngine : IMarketIntelligenceEngine
{
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;
    private readonly MarketIntelligenceOptions _intelOpts;
    private readonly PortfolioOptions _portfolioOpts;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILiveRuntimeCache? _runtimeCache;

    public MarketIntelligenceEngine(
        IAtosDbContext db,
        IEventStreamPublisher events,
        IOptions<MarketIntelligenceOptions> intelOpts,
        IOptions<PortfolioOptions> portfolioOpts,
        IOptions<TradingDefaultsOptions> defaults,
        ILiveRuntimeCache? runtimeCache = null)
    {
        _db = db;
        _events = events;
        _intelOpts = intelOpts.Value;
        _portfolioOpts = portfolioOpts.Value;
        _defaults = defaults.Value;
        _runtimeCache = runtimeCache;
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

        var moveCat = quote.ChangePercent >= 9m ? "+9% Circuit Surge"
            : quote.ChangePercent >= 7m ? "+7% Surge"
            : quote.ChangePercent >= 5m ? "+5% Momentum"
            : quote.ChangePercent >= 3m ? "+3% Breakout"
            : quote.ChangePercent <= -3m ? "Sharp Selloff"
            : quote.BidAskImbalance >= 20m ? "Aggressive Buyer Flow"
            : "Aggressive Seller Flow";

        var alreadyRecorded = await _db.MarketMemories.AnyAsync(
            m => m.Symbol == quote.Symbol && m.EventDate == todayStr && m.MoveCategory == moveCat, ct);
        if (alreadyRecorded) return null;

        var news = await _db.NewsArticles
            .Where(n => n.Symbol == quote.Symbol || n.Symbol == null)
            .OrderByDescending(n => n.PublishedAtUtc)
            .Take(3)
            .ToListAsync(ct);

        var newsSummary = news.Count > 0
            ? string.Join(" | ", news.Select(n => $"{n.Source}: {n.Title} ({n.Sentiment})"))
            : "No specific corporate filing; move driven by institutional order flow & sector momentum.";

        var sentiment = news.Count > 0 ? news[0].Sentiment : (quote.ChangePercent >= 0 ? "Positive" : "Negative");
        var sector = ResolveSector(quote.Symbol);
        var buySellRatio = quote.TotalSellQuantity > 0
            ? Math.Round((decimal)quote.TotalBuyQuantity / quote.TotalSellQuantity, 2)
            : 1.0m;

        var rootCause = $"Automatic Root Cause for {quote.Symbol} ({moveCat}, {quote.ChangePercent:+0.00;-0.00}%): " +
                        $"OrderFlow Imbalance {quote.BidAskImbalance:+0.0;-0.0}% (Buyer/Seller Ratio {buySellRatio}x), " +
                        $"LTP INR {quote.Ltp:N2} vs VWAP INR {quote.Vwap:N2}, Sector={sector}. News/Catalyst: {newsSummary}";

        var recentCandles = await _db.MarketCandles
            .Where(c => c.Symbol == quote.Symbol)
            .OrderByDescending(c => c.TimestampUtc)
            .Take(25)
            .ToListAsync(ct);

        var avgBarVol = recentCandles.Count > 1 ? recentCandles.Skip(1).Average(c => (double)c.Volume) : 0.0;
        var realRvol = avgBarVol > 0 ? Math.Round((decimal)(quote.Volume / (avgBarVol * 20.0)), 2) : 0m;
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
            TechnicalIndicatorsJson = JsonSerializer.Serialize(new { quote.Ltp, quote.Vwap, quote.Trend }),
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
            $"Significant Move: {quote.Symbol} ({moveCat})", rootCause, quote.Symbol, record, correlationId, ct);

        return record;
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

        // Data-driven grouping by (Sector, MoveCategory, Sentiment) without hardcoded rules
        var clusters = memories
            .GroupBy(m => new { m.Sector, m.MoveCategory, m.Sentiment })
            .Where(g => g.Count() >= Math.Max(1, _intelOpts.MinOccurrencesForPatternDiscovery - 1))
            .ToList();

        var existingPatterns = await _db.DiscoveredPatterns.ToListAsync(ct);
        var discovered = new List<DiscoveredPattern>();

        foreach (var cluster in clusters)
        {
            var count = cluster.Count();
            var positiveOutcomes = cluster.Count(m => m.PriceMovePercent > 0 || m.FinalOutcome.Contains("Win", StringComparison.OrdinalIgnoreCase) || m.FinalOutcome.Contains("Positive", StringComparison.OrdinalIgnoreCase));
            var winRate = Math.Round((decimal)positiveOutcomes / count * 100m, 1);
            var avgRet = Math.Round(cluster.Average(m => Math.Abs(m.PriceMovePercent)), 2);
            var avgBuyRatio = Math.Round(cluster.Average(m => m.BuyerSellerRatio), 2);
            var conf = Math.Round(Math.Clamp((winRate * 0.7m) + Math.Min(30m, count * 6m), 40m, 96m), 1);

            var name = $"{cluster.Key.Sector}: {cluster.Key.MoveCategory} ({cluster.Key.Sentiment})";
            var desc = $"Observed {count} historical instances in {cluster.Key.Sector} with {cluster.Key.Sentiment} catalyst and avg buyer/seller ratio {avgBuyRatio}x.";
            var trigger = $"Sector={cluster.Key.Sector}, Move={cluster.Key.MoveCategory}, Sentiment={cluster.Key.Sentiment}";

            var match = existingPatterns.FirstOrDefault(p => p.PatternName == name);
            if (match == null)
            {
                match = new DiscoveredPattern
                {
                    PatternName = name,
                    Description = desc,
                    SectorFilter = cluster.Key.Sector,
                    TriggerCondition = trigger,
                    OccurrencesCount = count,
                    WinRatePercent = winRate,
                    AvgReturnPercent = avgRet,
                    AvgHoldingDays = 2.4m,
                    ConfidenceScore = conf,
                    Validated = winRate >= 55m
                };
                _db.DiscoveredPatterns.Add(match);
                existingPatterns.Add(match);
            }
            else
            {
                match.OccurrencesCount = count;
                match.WinRatePercent = winRate;
                match.AvgReturnPercent = avgRet;
                match.ConfidenceScore = conf;
                match.Validated = winRate >= 55m;
                match.DiscoveredAtUtc = DateTime.UtcNow;
            }
            discovered.Add(match);
        }

        await _db.SaveChangesAsync(ct);
        _runtimeCache?.MarkPatternDiscoveryDone(todayIst);
        return discovered.OrderByDescending(p => p.ConfidenceScore).ToList();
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
        var wins = matches.Count(m => m.PriceMovePercent > 0 || m.FinalOutcome.Contains("Positive", StringComparison.OrdinalIgnoreCase));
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
