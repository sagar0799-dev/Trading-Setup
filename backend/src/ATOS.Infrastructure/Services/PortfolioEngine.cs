using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Multi-stock Portfolio Allocation, Intelligent Rotation, Paper-Trading Evaluation, and Market-Close Engine.
/// </summary>
public sealed class PortfolioEngine : IPortfolioEngine
{
    private readonly IAtosDbContext _db;
    private readonly IMarketDataCollector _collector;
    private readonly IMarketIntelligenceEngine _intelligence;
    private readonly IEventStreamPublisher _events;
    private readonly PortfolioOptions _portfolioOpts;
    private readonly PaperTradingOptions _paperOpts;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILiveRuntimeCache? _runtimeCache;

    public PortfolioEngine(
        IAtosDbContext db,
        IMarketDataCollector collector,
        IMarketIntelligenceEngine intelligence,
        IEventStreamPublisher events,
        IOptions<PortfolioOptions> portfolioOpts,
        IOptions<PaperTradingOptions> paperOpts,
        IOptions<TradingDefaultsOptions> defaults,
        ILiveRuntimeCache? runtimeCache = null)
    {
        _db = db;
        _collector = collector;
        _intelligence = intelligence;
        _events = events;
        _portfolioOpts = portfolioOpts.Value;
        _paperOpts = paperOpts.Value;
        _defaults = defaults.Value;
        _runtimeCache = runtimeCache;
    }

    public string ResolveSector(string symbol) =>
        _portfolioOpts.SymbolSectors.TryGetValue(symbol.ToUpperInvariant(), out var sec) ? sec : "Diversified";

    public async Task<PortfolioAllocationPlan> BuildAllocationPlanAsync(CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
        var quotes = await _db.MarketQuotes.ToListAsync(ct);
        var capital = settings.TotalCapital <= 0 ? _defaults.InitialCapital : settings.TotalCapital;

        var candidates = quotes
            .Where(q => q.Ltp > 0 && q.LatestConfidence >= _portfolioOpts.MinConfidenceForAllocation && q.LatestDecision != "SELL")
            .OrderByDescending(q => q.LatestAiScore)
            .ToList();

        // If fewer than 3 meet strict threshold, fall back to top ranked bullish/neutral equities for planning preview
        if (candidates.Count == 0)
        {
            candidates = quotes.Where(q => q.Ltp > 0).OrderByDescending(q => q.LatestAiScore).Take(Math.Min(5, _portfolioOpts.MaxPortfolioHoldings)).ToList();
        }

        var maxInvestablePct = Math.Max(0m, 100m - _portfolioOpts.MinCashReservePercent);
        var sectorUsed = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var allocations = new List<PortfolioAllocationItem>();
        decimal totalAllocatedPct = 0m;

        var scoreSum = candidates.Take(_portfolioOpts.MaxPortfolioHoldings).Sum(c => Math.Max(1m, c.LatestAiScore));
        foreach (var q in candidates.Take(_portfolioOpts.MaxPortfolioHoldings))
        {
            var sector = ResolveSector(q.Symbol);
            var sectorAvail = _portfolioOpts.MaxSectorAllocationPercent - sectorUsed.GetValueOrDefault(sector, 0m);
            var globalAvail = maxInvestablePct - totalAllocatedPct;
            if (sectorAvail <= 1m || globalAvail <= 1m) continue;

            var rawWeight = scoreSum > 0 ? Math.Round((q.LatestAiScore / scoreSum) * maxInvestablePct, 1) : 15m;
            var cappedWeight = Math.Min(rawWeight, Math.Min(_portfolioOpts.MaxSingleStockAllocationPercent, Math.Min(sectorAvail, globalAvail)));
            if (cappedWeight < 2m) continue;

            var allocCapital = Math.Round(capital * (cappedWeight / 100m), 2);
            var qty = q.Ltp > 0 ? (int)Math.Floor(allocCapital / q.Ltp) : 0;
            if (qty <= 0) continue;

            sectorUsed[sector] = Math.Round(sectorUsed.GetValueOrDefault(sector, 0m) + cappedWeight, 1);
            totalAllocatedPct = Math.Round(totalAllocatedPct + cappedWeight, 1);

            allocations.Add(new PortfolioAllocationItem(
                q.Symbol,
                sector,
                cappedWeight,
                allocCapital,
                qty,
                q.Ltp,
                q.LatestConfidence,
                Math.Round(1.5m + (q.LatestAiScore - 50m) * 0.05m, 2),
                Math.Round(settings.MaxRiskPerTradePercent, 2),
                sector
            ));
        }

        var cashPct = Math.Round(100m - totalAllocatedPct, 1);
        var cashAmt = Math.Round(capital * (cashPct / 100m), 2);

        // Diversification score (0-100) using Herfindahl-Hirschman Index across sectors
        var totalSectorWeight = sectorUsed.Values.Sum();
        var hhi = totalSectorWeight > 0
            ? sectorUsed.Values.Sum(w => (double)Math.Pow((double)(w / totalSectorWeight), 2))
            : 1.0;
        var diversificationScore = Math.Round((decimal)Math.Clamp((1.0 - hhi) * 125.0, 20.0, 99.0), 1);

        // Identify stocks to sell (open positions with weak AI score or over-concentration)
        var openPositions = await _db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
        var stocksToSell = new List<PortfolioSellRecommendation>();
        foreach (var pos in openPositions)
        {
            var q = quotes.FirstOrDefault(x => x.Symbol == pos.Symbol);
            var conf = q?.LatestConfidence ?? 70m;
            if (conf < 60m || q?.LatestDecision == "SELL")
            {
                stocksToSell.Add(new PortfolioSellRecommendation(
                    pos.Symbol,
                    ResolveSector(pos.Symbol),
                    $"Confidence dropped to {conf}% ({q?.Trend ?? "Weak"}); rebalance into higher-conviction sectors.",
                    conf));
            }
        }

        return new PortfolioAllocationPlan(
            capital,
            cashPct,
            cashAmt,
            totalAllocatedPct,
            diversificationScore,
            sectorUsed,
            allocations,
            stocksToSell,
            $"Diversified across {allocations.Count} equities and {sectorUsed.Count} sectors (Diversification Score: {diversificationScore}/100) with {cashPct}% cash reserve."
        );
    }

    public async Task<IReadOnlyList<RotationRecommendation>> EvaluateRotationsAsync(CancellationToken ct = default)
    {
        if (_runtimeCache?.TryGetHasOpenPositions() == false)
            return Array.Empty<RotationRecommendation>();

        var openPositions = await _db.Positions.Where(p => p.IsOpen).ToListAsync(ct);
        _runtimeCache?.SetHasOpenPositions(openPositions.Count > 0);
        if (openPositions.Count == 0) return Array.Empty<RotationRecommendation>();

        var liveQuotes = _runtimeCache?.GetQuotesSnapshot();
        var quotes = liveQuotes is { Count: > 0 } ? liveQuotes.ToList() : await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
        var heldSymbols = openPositions.Select(p => p.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bestUnheld = quotes
            .Where(q => !heldSymbols.Contains(q.Symbol) && q.LatestDecision == "BUY")
            .OrderByDescending(q => q.LatestConfidence)
            .FirstOrDefault();

        if (bestUnheld == null) return Array.Empty<RotationRecommendation>();

        var turnoverCost = (_paperOpts.BrokeragePercent + _paperOpts.TaxesAndChargesPercent + _paperOpts.SlippagePercent) * 2m;
        var recommendations = new List<RotationRecommendation>();

        foreach (var pos in openPositions)
        {
            var curQuote = quotes.FirstOrDefault(q => q.Symbol == pos.Symbol);
            var curConf = curQuote?.LatestConfidence ?? 70m;
            var delta = Math.Round(bestUnheld.LatestConfidence - curConf, 1);
            var shouldRotate = delta >= _portfolioOpts.MinRotationConfidenceDelta && turnoverCost <= _portfolioOpts.MaxRotationTurnoverCostPercent;

            recommendations.Add(new RotationRecommendation(
                shouldRotate,
                pos.Symbol,
                curConf,
                bestUnheld.Symbol,
                bestUnheld.LatestConfidence,
                delta,
                Math.Round(turnoverCost, 3),
                shouldRotate
                    ? $"Rotate {pos.Symbol} ({curConf}%) -> {bestUnheld.Symbol} ({bestUnheld.LatestConfidence}%): +{delta}% confidence edge exceeds {_portfolioOpts.MinRotationConfidenceDelta}% gate with {turnoverCost:F3}% cost."
                    : $"Hold {pos.Symbol} ({curConf}%): confidence delta vs {bestUnheld.Symbol} ({bestUnheld.LatestConfidence}%) is {delta:+#.0;-#.0;0}% (requires >= {_portfolioOpts.MinRotationConfidenceDelta}%)."
            ));
        }

        return recommendations;
    }

    public async Task<PaperTradingSummaryDto> StartPaperTradingAsync(CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings == null)
        {
            settings = new SystemSettings();
            _db.SystemSettings.Add(settings);
        }

        settings.PaperTradingMode = true;
        settings.PaperTradingStarted = true;
        settings.PaperTradingStartedAtUtc = DateTime.UtcNow;
        settings.UpdatedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _events.PublishAsync(EventCategory.System, EventSeverity.Success, "PaperTradingEngine",
            "Paper Trading Started (Day 1)",
            $"Paper trading session initiated with virtual capital INR {settings.TotalCapital:N2}. Only real executed trades from this moment forward are recorded.",
            ct: ct);

        return await GetPaperTradingSummaryAsync(ct);
    }

    public async Task<PaperTradingSummaryDto> StopPaperTradingAsync(CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings != null)
        {
            settings.PaperTradingStarted = false;
            settings.PaperTradingStartedAtUtc = null;
            settings.AutoTradingEnabled = false;
            settings.UpdatedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);

            await _events.PublishAsync(EventCategory.System, EventSeverity.Info, "PaperTradingEngine",
                "Paper Trading Stopped", "Paper trading session stopped by operator.", ct: ct);
        }

        return await GetPaperTradingSummaryAsync(ct);
    }

    public async Task<PaperTradingSummaryDto> GetPaperTradingSummaryAsync(CancellationToken ct = default)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
        var initialCapital = settings.TotalCapital <= 0 ? _defaults.InitialCapital : settings.TotalCapital;

        if (!settings.PaperTradingStarted || !settings.PaperTradingStartedAtUtc.HasValue)
        {
            return new PaperTradingSummaryDto(
                false,
                null,
                0,
                _paperOpts.EvaluationPeriodDays,
                initialCapital,
                initialCapital,
                0m,
                0m,
                0m,
                0m,
                0,
                0,
                0,
                null,
                null,
                0m,
                0m,
                0m,
                0,
                0,
                "Not Started",
                Array.Empty<DailyPerformancePoint>(),
                new Dictionary<string, decimal> { ["Cash Reserve"] = 100.0m }
            );
        }

        var startedAt = settings.PaperTradingStartedAtUtc.Value;
        var ledger = await _db.TradeLedgers
            .Where(t => t.IsPaperTrade && t.SellTimeUtc >= startedAt)
            .OrderBy(t => t.SellTimeUtc)
            .ToListAsync(ct);
        var openPositions = await _db.Positions.Where(p => p.IsOpen && p.OpenedAtUtc >= startedAt).ToListAsync(ct);

        var realizedNet = ledger.Sum(t => t.NetPnl);
        var unrealized = openPositions.Sum(p => p.UnrealizedPnl);
        var netProfit = Math.Round(realizedNet + unrealized, 2);
        var currentCapital = Math.Round(initialCapital + netProfit, 2);
        var returnPct = initialCapital > 0 ? Math.Round((netProfit / initialCapital) * 100m, 2) : 0m;

        var wins = ledger.Count(t => t.NetPnl > 0);
        var losses = ledger.Count(t => t.NetPnl < 0);
        var totalClosed = ledger.Count;
        decimal? winRate = totalClosed > 0 ? Math.Round((decimal)wins / totalClosed * 100m, 1) : null;
        decimal? lossRate = totalClosed > 0 ? Math.Round((decimal)losses / totalClosed * 100m, 1) : null;

        var bestTrade = ledger.Count > 0 ? ledger.Max(t => t.NetPnl) : 0m;
        var worstTrade = ledger.Count > 0 ? ledger.Min(t => t.NetPnl) : 0m;

        // Compute Max Drawdown across actual closed ledger equity
        decimal equity = initialCapital, peak = initialCapital, maxDdPct = 0m;
        foreach (var t in ledger)
        {
            equity += t.NetPnl;
            if (equity > peak) peak = equity;
            if (peak > 0)
            {
                var dd = ((peak - equity) / peak) * 100m;
                if (dd > maxDdPct) maxDdPct = dd;
            }
        }
        maxDdPct = Math.Round(maxDdPct, 2);

        var dailyPerf = ledger
            .GroupBy(t => t.SellTimeUtc.AddMinutes(_defaults.IstOffsetMinutes).ToString("yyyy-MM-dd"))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var pnl = Math.Round(g.Sum(x => x.NetPnl), 2);
                return new DailyPerformancePoint(g.Key, pnl, Math.Round((pnl / initialCapital) * 100m, 2), g.Count());
            })
            .ToList();

        var istStartDate = startedAt.AddMinutes(_defaults.IstOffsetMinutes).Date;
        var istTodayDate = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes).Date;
        var elapsedDays = Math.Max(1, (int)(istTodayDate - istStartDate).TotalDays + 1);

        var sectorAlloc = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        decimal deployed = 0m;
        foreach (var p in openPositions)
        {
            var val = p.AverageEntryPrice * p.Quantity;
            deployed += val;
            var sec = ResolveSector(p.Symbol);
            sectorAlloc[sec] = Math.Round(sectorAlloc.GetValueOrDefault(sec, 0m) + (val / initialCapital) * 100m, 1);
        }
        sectorAlloc["Cash Reserve"] = Math.Round(Math.Max(0m, ((initialCapital - deployed) / initialCapital) * 100m), 1);

        var totalProfit = Math.Round(ledger.Where(t => t.NetPnl > 0).Sum(t => t.NetPnl), 2);
        var totalLoss = Math.Round(Math.Abs(ledger.Where(t => t.NetPnl < 0).Sum(t => t.NetPnl)), 2);

        var passed = elapsedDays >= _paperOpts.EvaluationPeriodDays
                     && totalClosed >= _paperOpts.PassMinTradesCount
                     && (winRate ?? 0m) >= _paperOpts.PassMinWinRatePercent
                     && maxDdPct <= _paperOpts.PassMaxDrawdownPercent
                     && returnPct >= _paperOpts.PassMinReturnPercent;

        var status = totalClosed == 0
            ? $"Active (Day {elapsedDays} — No Trades Yet)"
            : elapsedDays < _paperOpts.EvaluationPeriodDays
                ? $"Evaluating (Day {elapsedDays}/{_paperOpts.EvaluationPeriodDays})"
                : passed ? "READY FOR LIVE TRADING" : "FAIL";

        return new PaperTradingSummaryDto(
            true,
            startedAt,
            elapsedDays,
            _paperOpts.EvaluationPeriodDays,
            initialCapital,
            currentCapital,
            totalProfit,
            totalLoss,
            netProfit,
            returnPct,
            totalClosed,
            wins,
            losses,
            winRate,
            lossRate,
            maxDdPct,
            bestTrade,
            worstTrade,
            openPositions.Count,
            totalClosed,
            status,
            dailyPerf,
            sectorAlloc
        );
    }

    public async Task<IReadOnlyList<LivePositionCardDto>> GetLivePositionCardsAsync(CancellationToken ct = default)
    {
        var openPositions = await _db.Positions.Where(p => p.IsOpen).OrderByDescending(p => p.OpenedAtUtc).ToListAsync(ct);
        if (openPositions.Count == 0) return Array.Empty<LivePositionCardDto>();

        var quotes = await _db.MarketQuotes.ToListAsync(ct);
        var news = await _db.NewsArticles.OrderByDescending(n => n.PublishedAtUtc).Take(30).ToListAsync(ct);

        var cards = new List<LivePositionCardDto>();
        foreach (var p in openPositions)
        {
            var q = quotes.FirstOrDefault(x => x.Symbol == p.Symbol);
            var symNews = news.Where(n => string.Equals(n.Symbol, p.Symbol, StringComparison.OrdinalIgnoreCase)).ToList();
            var sentiment = symNews.Count > 0 ? symNews[0].Sentiment : "Neutral";
            var imbalance = q?.BidAskImbalance ?? 0m;
            var pressure = imbalance > 5m ? "Buyers Dominant" : imbalance < -5m ? "Sellers Dominant" : "Balanced";
            var cost = p.AverageEntryPrice * p.Quantity;
            var retPct = cost > 0 ? Math.Round((p.UnrealizedPnl / cost) * 100m, 2) : 0m;

            cards.Add(new LivePositionCardDto(
                p.Id,
                p.Symbol,
                ResolveSector(p.Symbol),
                p.Side.ToString().ToUpperInvariant(),
                p.Quantity,
                p.AverageEntryPrice,
                p.CurrentPrice,
                p.UnrealizedPnl,
                retPct,
                p.StopLoss,
                p.TargetPrice,
                p.TrailingStop,
                q?.LatestConfidence ?? 75m,
                Math.Round((DateTime.UtcNow - p.OpenedAtUtc).TotalMinutes, 1),
                sentiment,
                pressure,
                imbalance
            ));
        }

        return cards;
    }

    public async Task<MarketCloseReport> RunMarketCloseProcessingAsync(CancellationToken ct = default, string? tradingDateIst = null)
    {
        var corrId = Guid.NewGuid().ToString("N")[..12];
        await _collector.RefreshQuotesAsync(persistToDb: true, ct);
        var quotes = await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
        foreach (var q in quotes)
        {
            await _intelligence.EvaluateQuoteMoveAsync(q, corrId, ct);
        }
        foreach (var q in quotes.Take(5))
        {
            await _collector.GetOrFetchHistoricalCandlesAsync(q.Symbol, _defaults.DefaultTimeframe, _defaults.DefaultCandleLookbackCount, ct);
        }
        var discoveryReports = await _intelligence.LearnFromDiscoveryUniverseAsync(ct);
        var dailyWinnersReport = await _intelligence.AnalyzeDailyTopGainersAsync(ct);
        var patterns = await _intelligence.RunPatternDiscoveryAsync(ct);

        var todayIst = string.IsNullOrWhiteSpace(tradingDateIst)
            ? DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes).ToString("yyyy-MM-dd")
            : tradingDateIst;
        var summary = await GetPaperTradingSummaryAsync(ct);
        var ledger = await _db.TradeLedgers.OrderByDescending(t => t.SellTimeUtc).ToListAsync(ct);

        var bestSym = ledger.Count > 0 ? ledger.OrderByDescending(t => t.NetPnl).First().Symbol : "N/A";
        var worstSym = ledger.Count > 0 ? ledger.OrderBy(t => t.NetPnl).First().Symbol : "N/A";
        var nextWatchlist = string.Join(",", quotes.OrderByDescending(q => q.LatestAiScore).Take(8).Select(q => q.Symbol));

        var report = new MarketCloseReport
        {
            TradingDate = todayIst,
            TotalTrades = summary.TotalTrades,
            WinningTrades = summary.WinningTrades,
            LosingTrades = summary.LosingTrades,
            NetPnl = summary.NetProfit,
            WinRatePercent = summary.WinRatePercent ?? 0m,
            MaxDrawdownPercent = summary.MaxDrawdownPercent,
            BestPerformingSymbol = bestSym,
            WorstPerformingSymbol = worstSym,
            NextSessionWatchlistCsv = nextWatchlist,
            SummaryReport = $"End-of-Day {todayIst}: {summary.TotalTrades} closed trades, WinRate={(summary.WinRatePercent.HasValue ? $"{summary.WinRatePercent}%" : "N/A")}, NetP&L=INR {summary.NetProfit:N2}, MaxDD={summary.MaxDrawdownPercent}%.",
            RetrainingInsights = $"Prioritize high-RVOL setups in top sectors ({string.Join(", ", summary.PortfolioAllocation.Keys.Take(3))}); avoid low-volume entries seen in {worstSym}."
        };

        _db.MarketCloseReports.Add(report);
        await _db.SaveChangesAsync(ct);

        await _events.PublishAsync(EventCategory.Learning, EventSeverity.Success, "MarketCloseProcessor",
            $"Market Close Complete ({todayIst})", report.SummaryReport, null, report, corrId, ct);

        return report;
    }
}
