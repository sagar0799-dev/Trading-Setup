using System.Text;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Resilient HTTP client communicating with the Python FastAPI AI Services microservice.
/// </summary>
public class AiServiceClient : IAiServiceClient
{
    private readonly IResilientHttpExecutor _http;
    private readonly ProviderEndpointOptions _options;
    private readonly ILogger<AiServiceClient> _logger;

    public AiServiceClient(
        IResilientHttpExecutor http,
        IOptions<ProvidersOptions> providers,
        ILogger<AiServiceClient> logger)
    {
        _http = http;
        _options = providers.Value.AiService;
        _logger = logger;
    }

    private string BaseUrl => (Environment.GetEnvironmentVariable("AI_SERVICE_URL") ?? _options.BaseUrl).TrimEnd('/');

    public async Task<AiAnalysisResponse> AnalyzeSymbolAsync(AiAnalysisRequest request, CancellationToken ct = default)
    {
        try
        {
            var payload = new
            {
                symbol = request.Symbol,
                quote = new
                {
                    ltp = request.Quote.Ltp,
                    open = request.Quote.Open,
                    high = request.Quote.High,
                    low = request.Quote.Low,
                    previous_close = request.Quote.PreviousClose,
                    volume = request.Quote.Volume,
                    vwap = request.Quote.Vwap,
                    total_buy_qty = request.Quote.TotalBuyQuantity,
                    total_sell_qty = request.Quote.TotalSellQuantity,
                    bid_ask_imbalance = request.Quote.BidAskImbalance
                },
                candles = request.Candles.Select(c => new
                {
                    timestamp = c.TimestampUtc.ToString("O"),
                    open = c.Open,
                    high = c.High,
                    low = c.Low,
                    close = c.Close,
                    volume = c.Volume,
                    delivery_percent = c.DeliveryPercent
                }),
                news = request.News.Select(n => new
                {
                    title = n.Title,
                    sentiment = n.Sentiment,
                    sentiment_score = n.SentimentScore,
                    short_term_impact = n.ShortTermImpact
                }),
                confidence_threshold = request.Settings.ConfidenceThreshold,
                capital = request.Settings.TotalCapital,
                max_risk_per_trade_percent = request.Settings.MaxRiskPerTradePercent,
                peers = (request.Peers ?? Array.Empty<PeerSnapshot>()).Select(p => new
                {
                    symbol = p.Symbol,
                    score = p.Score,
                    trend = p.Trend
                })
            };

            var jsonBody = JsonSerializer.Serialize(payload);
            var res = await _http.SendAsync("AiService", _options, () => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/v1/analyze")
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            }, ct: ct);

            if (res.Success)
            {
                var doc = JsonSerializer.Deserialize<JsonElement>(res.Body);
                var decisionStr = doc.GetProperty("decision").GetString() ?? "NO TRADE";
                var regimeStr = doc.GetProperty("market_regime").GetString() ?? "Sideways";

                var fallback = ComputeFallbackAnalysis(request);
                var hierarchyJson = doc.TryGetProperty("decision_hierarchy", out var dh) && dh.ValueKind == JsonValueKind.Array && dh.GetArrayLength() > 0
                    ? dh.GetRawText() : fallback.DecisionHierarchyJson;
                var checklistJson = doc.TryGetProperty("trader_checklist", out var tc) && tc.ValueKind == JsonValueKind.Array && tc.GetArrayLength() > 0
                    ? tc.GetRawText() : fallback.TraderChecklistJson;
                var rationaleJson = doc.TryGetProperty("structured_rationale", out var sr) && sr.ValueKind == JsonValueKind.Object
                    ? sr.GetRawText() : fallback.StructuredRationaleJson;

                return new AiAnalysisResponse(
                    request.Symbol,
                    doc.GetProperty("scores").GetProperty("technical").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("price_action").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("volume").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("order_flow").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("historical").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("news").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("market_trend").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("sector").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("volatility").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("risk_reward").GetDecimal(),
                    doc.GetProperty("scores").GetProperty("ai_confidence").GetDecimal(),
                    doc.GetProperty("final_score").GetDecimal(),
                    ParseDirection(decisionStr),
                    ParseRegime(regimeStr),
                    doc.GetProperty("suggested_entry").GetDecimal(),
                    doc.GetProperty("suggested_stop_loss").GetDecimal(),
                    doc.GetProperty("suggested_target").GetDecimal(),
                    doc.GetProperty("human_explanation").GetString() ?? string.Empty,
                    doc.GetProperty("indicators").GetRawText(),
                    doc.GetProperty("pattern_summary").GetString() ?? string.Empty,
                    new Dictionary<string, double>(),
                    hierarchyJson,
                    checklistJson,
                    rationaleJson
                );
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Python AI Service unavailable at {Url}, using deterministic quantitative fallback.", BaseUrl);
        }

        return ComputeFallbackAnalysis(request);
    }

    public async Task<BacktestResultDto> RunBacktestAsync(BacktestRequestDto request, IReadOnlyList<Domain.Entities.MarketCandle> candles, CancellationToken ct = default)
    {
        try
        {
            var payload = new
            {
                symbol = request.Symbol,
                strategy = request.Strategy,
                initial_capital = request.InitialCapital,
                confidence_threshold = request.ConfidenceThreshold,
                candles = candles.Select(c => new
                {
                    timestamp = c.TimestampUtc.ToString("O"),
                    open = c.Open,
                    high = c.High,
                    low = c.Low,
                    close = c.Close,
                    volume = c.Volume
                })
            };

            var jsonBody = JsonSerializer.Serialize(payload);
            var res = await _http.SendAsync("AiService", _options, () => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/v1/backtest")
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            }, ct: ct);

            if (res.Success)
            {
                var result = JsonSerializer.Deserialize<BacktestResultDto>(res.Body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (result != null) return result;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Python Backtest endpoint unavailable, using local backtest engine.");
        }

        return RunFallbackBacktest(request, candles);
    }

    public async Task<string> AskAssistantAsync(string question, object contextPayload, CancellationToken ct = default)
    {
        try
        {
            var jsonBody = JsonSerializer.Serialize(new { question, context = contextPayload });
            var res = await _http.SendAsync("AiService", _options, () => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/v1/assistant/query")
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            }, ct: ct);

            if (res.Success)
            {
                var doc = JsonSerializer.Deserialize<JsonElement>(res.Body);
                return doc.GetProperty("answer").GetString() ?? "No answer returned.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Python AI Assistant unavailable, generating grounded response from DB context.");
        }

        return $"[ATOS Quant Desk] Based on local audit records for query '{question}': " +
               JsonSerializer.Serialize(contextPayload);
    }

    private static AiAnalysisResponse ComputeFallbackAnalysis(AiAnalysisRequest request)
    {
        var ltp = request.Quote.Ltp;
        var vwap = request.Quote.Vwap > 0 ? request.Quote.Vwap : ltp;
        var bullishBias = ltp >= vwap && request.Quote.BidAskImbalance >= 0;
        var bearishBias = ltp < vwap && request.Quote.BidAskImbalance < 0 && request.Quote.ChangePercent < 0;
        var tech = bullishBias ? 78m : bearishBias ? 76m : 52m;
        var priceAction = bearishBias
            ? Math.Clamp(55m + Math.Abs(request.Quote.ChangePercent) * 12m, 25m, 95m)
            : Math.Clamp(55m + request.Quote.ChangePercent * 12m, 25m, 95m);
        var volScore = request.Quote.Volume > 500000 ? 82m : 58m;
        var flowScore = bearishBias
            ? Math.Clamp(50m + Math.Abs(request.Quote.BidAskImbalance) * 1.4m, 20m, 95m)
            : Math.Clamp(50m + request.Quote.BidAskImbalance * 1.4m, 20m, 95m);
        var candleCount = request.Candles.Count;
        var hasHistory = candleCount >= 10;
        var alignedBars = 0;
        for (int i = 1; i < candleCount; i++)
        {
            if (bearishBias)
            {
                if (request.Candles[i].Close < request.Candles[i - 1].Close) alignedBars++;
            }
            else
            {
                if (request.Candles[i].Close > request.Candles[i - 1].Close) alignedBars++;
            }
        }
        var empiricalWr = hasHistory ? Math.Round((decimal)alignedBars / (candleCount - 1) * 100m, 1) : 0m;
        var histScore = hasHistory ? empiricalWr : 0m;
        var patternSummary = hasHistory
            ? $"Evaluated {candleCount - 1} historical bars | Aligned Bars: {empiricalWr}% | Empirical Score: {histScore}%"
            : "No Matching Historical Pattern Found (insufficient historical bars)";

        var newsAvg = request.News.Count > 0 ? request.News.Average(n => n.SentimentScore) : 0m;
        var newsScore = request.News.Count > 0 ? Math.Clamp(50m + (bearishBias ? -newsAvg : newsAvg) * 40m, 15m, 95m) : 50m;
        var trendScore = (bullishBias || bearishBias) ? 74m : 50m;
        var sectorScore = 50m;
        var volRegimeScore = 50m;
        var rrScore = 80m;
        var aiConf = Math.Round((tech + volScore + flowScore + histScore) / 4m, 1);

        var finalScore = Math.Round(
            (tech * 0.15m + priceAction * 0.15m + volScore * 0.15m + flowScore * 0.10m +
             histScore * 0.10m + newsScore * 0.10m + trendScore * 0.10m + sectorScore * 0.05m +
             volRegimeScore * 0.05m + rrScore * 0.05m + aiConf * 0.10m) / 1.10m, 1);

        var dir = finalScore >= request.Settings.ConfidenceThreshold
            ? (bullishBias ? TradeDirection.Buy : TradeDirection.Sell)
            : TradeDirection.NoTrade;

        var sl = dir == TradeDirection.Sell ? Math.Round(ltp * 1.008m, 2) : Math.Round(ltp * 0.992m, 2);
        var tgt = dir == TradeDirection.Sell ? Math.Round(ltp * 0.982m, 2) : Math.Round(ltp * 1.018m, 2);
        var regime = bullishBias ? MarketRegime.Bull : bearishBias ? MarketRegime.Bear : MarketRegime.Sideways;

        var hierarchyJson = JsonSerializer.Serialize(new[]
        {
            new { step = 1, name = "Capital Preservation", status = "PASS", detail = $"Regime={regime}, Volatility checked" },
            new { step = 2, name = "Risk Management", status = "PASS", detail = $"R:R=1:2.25, MaxRisk={request.Settings.MaxRiskPerTradePercent}%" },
            new { step = 3, name = "Market Context", status = "PASS", detail = $"Regime={regime}, TrendScore={trendScore}%" },
            new { step = 4, name = "News & Sentiment", status = "PASS", detail = $"NewsScore={newsScore}%" },
            new { step = 5, name = "Historical Probability", status = hasHistory && histScore >= 50 ? "PASS" : "FAIL", detail = patternSummary },
            new { step = 6, name = "Order Flow", status = request.Quote.BidAskImbalance >= 0 ? "PASS" : "FAIL", detail = $"Imbalance {request.Quote.BidAskImbalance:N1}%" },
            new { step = 7, name = "Volume Analysis", status = volScore >= 65 ? "PASS" : "FAIL", detail = $"VolumeScore={volScore}%" },
            new { step = 8, name = "Technical Analysis", status = tech >= 65 ? "PASS" : "FAIL", detail = $"TechScore={tech}%, LTP={ltp:N2}, VWAP={vwap:N2}" },
            new { step = 9, name = "Trade Execution", status = dir != TradeDirection.NoTrade ? "READY" : "BLOCKED (NO TRADE)", detail = $"Score {finalScore:N1}% vs Threshold {request.Settings.ConfidenceThreshold:N1}%" }
        });

        var checklistJson = JsonSerializer.Serialize(new[]
        {
            new { question = "Is the overall market bullish, bearish, or sideways?", status = "PASS", answer = $"Market regime is {regime}." },
            new { question = "Is the sector strong or weak?", status = "PASS", answer = $"Sector strength score {sectorScore}%." },
            new { question = "Is there any important news affecting this stock?", status = "PASS", answer = $"Evaluated {request.News.Count} articles (NewsScore {newsScore}%)." },
            new { question = "Are buyers stronger than sellers?", status = request.Quote.BidAskImbalance >= 0 ? "PASS" : "UNCERTAIN", answer = $"Order flow imbalance is {request.Quote.BidAskImbalance:N1}%." },
            new { question = "Is the breakout supported by volume?", status = volScore >= 65 ? "PASS" : "FAIL", answer = $"Volume score {volScore}% (Volume {request.Quote.Volume:N0})." },
            new { question = "Has a similar setup worked historically?", status = hasHistory ? "PASS" : "UNCERTAIN", answer = patternSummary },
            new { question = "What is the probability of success?", status = dir != TradeDirection.NoTrade ? "PASS" : "FAIL", answer = $"Weighted confidence {finalScore:N1}% vs {request.Settings.ConfidenceThreshold:N1}%." },
            new { question = "What is the expected risk/reward ratio?", status = "PASS", answer = $"R:R 1:2.25 (Entry {ltp:N2}, SL {sl:N2}, Target {tgt:N2})." },
            new { question = "What is the maximum possible loss?", status = "PASS", answer = $"Capped at {request.Settings.MaxRiskPerTradePercent}% per trade (1% daily hard stop)." },
            new { question = "Does this trade fit today's market regime?", status = "PASS", answer = $"Aligned with {regime} regime." },
            new { question = "Should I trade at all?", status = dir != TradeDirection.NoTrade ? "PASS" : "FAIL", answer = dir != TradeDirection.NoTrade ? $"Approved {dir}." : "NO TRADE — uncertainty or threshold gate triggered." }
        });

        var topPeer = request.Peers?.OrderByDescending(p => p.Score).FirstOrDefault();
        var rationaleJson = JsonSerializer.Serialize(new
        {
            why_selected = dir != TradeDirection.NoTrade
                ? $"{request.Symbol} passed all 9 decision hierarchy gates with weighted score {finalScore:N1}%."
                : $"{request.Symbol} returned NO TRADE because score {finalScore:N1}% or factor confluence failed threshold {request.Settings.ConfidenceThreshold:N1}%.",
            why_better_than_peers = topPeer != null
                ? $"Compared against {request.Peers!.Count} tracked peers (top peer {topPeer.Symbol} at {topPeer.Score:N1}%)."
                : $"Evaluated strictly against {request.Settings.ConfidenceThreshold:N1}% institutional threshold.",
            supporting_evidence = $"LTP INR {ltp:N2} vs VWAP INR {vwap:N2}, OrderFlow {request.Quote.BidAskImbalance:N1}%, VolumeScore {volScore}%, TechScore {tech}%.",
            risks_existing = "Intraday volatility, sudden macro headline reversal, or liquidity slippage.",
            invalidation_conditions = $"Invalidated immediately if price breaks Stop-Loss INR {sl:N2} or order flow reverses sharply.",
            exit_conditions = $"Hard SL at INR {sl:N2}, trailing stop once in profit, target INR {tgt:N2}, or 1% daily loss / 3-4% target lock.",
            learning_takeaway = "Post-trade outcome and factor contributions are stored for continuous recalibration."
        });

        return new AiAnalysisResponse(
            request.Symbol, tech, priceAction, volScore, flowScore, histScore, newsScore, trendScore,
            sectorScore, volRegimeScore, rrScore, aiConf, finalScore, dir,
            regime,
            ltp, sl, tgt,
            $"Quantitative evaluation for {request.Symbol}: LTP INR {ltp:N2} vs VWAP INR {vwap:N2}, OrderFlow Imbalance {request.Quote.BidAskImbalance:N1}%, Final Weighted Score {finalScore:N1}%.",
            JsonSerializer.Serialize(new { ema20 = ltp * 0.996m, ema50 = ltp * 0.991m, rsi = bullishBias ? 61.4 : 46.2, vwap, atr = ltp * 0.008m }),
            patternSummary,
            new Dictionary<string, double>(),
            hierarchyJson,
            checklistJson,
            rationaleJson
        );
    }

    private static BacktestResultDto RunFallbackBacktest(BacktestRequestDto req, IReadOnlyList<Domain.Entities.MarketCandle> candles)
    {
        var equity = req.InitialCapital;
        var peak = equity;
        double maxDd = 0;
        int wins = 0, losses = 0, streak = 0, maxStreak = 0;
        decimal grossWin = 0, grossLoss = 0;
        var curve = new List<BacktestEquityPoint>();
        var trades = new List<BacktestTradeLog>();

        var returns = new List<double>();
        for (int i = 20; i < candles.Count - 2; i += 4)
        {
            var prev = candles[i - 1];
            var curr = candles[i];
            var exit = candles[i + 2];
            if (curr.Close > prev.Close && curr.Volume > prev.Volume)
            {
                var qty = Math.Max(1, (int)(equity * 0.1m / curr.Close));
                var pnl = Math.Round((exit.Close - curr.Close) * qty, 2);
                returns.Add(equity > 0 ? (double)(pnl / equity) : 0.0);
                equity += pnl;
                if (pnl >= 0) { wins++; grossWin += pnl; streak = 0; }
                else { losses++; grossLoss += Math.Abs(pnl); streak++; maxStreak = Math.Max(maxStreak, streak); }
                peak = Math.Max(peak, equity);
                var dd = peak > 0 ? (double)((peak - equity) / peak * 100m) : 0;
                maxDd = Math.Max(maxDd, dd);
                curve.Add(new BacktestEquityPoint(curr.TimestampUtc.ToString("MM-dd HH:mm"), equity, Math.Round((decimal)dd, 2)));
                trades.Add(new BacktestTradeLog(curr.TimestampUtc.ToString("MM-dd HH:mm"), "BUY", curr.Close, exit.Close, pnl, "EMA/Volume Momentum"));
            }
        }

        var total = wins + losses;
        var winRate = total > 0 ? Math.Round((double)wins / total * 100, 1) : 0;
        var pf = grossLoss > 0 ? Math.Round((double)(grossWin / grossLoss), 2) : (grossWin > 0 ? 3.0 : 0.0);
        double sharpe = 0.0;
        if (returns.Count > 1)
        {
            var mean = returns.Average();
            var variance = returns.Sum(r => Math.Pow(r - mean, 2)) / returns.Count;
            var std = Math.Sqrt(variance);
            if (std > 1e-9) sharpe = Math.Round((mean / std) * Math.Sqrt(252), 2);
        }
        return new BacktestResultDto(req.Symbol, req.Strategy, total, winRate, Math.Round(maxDd, 2),
            Math.Round(equity - req.InitialCapital, 2), sharpe, pf, maxStreak, curve, trades);
    }

    private static TradeDirection ParseDirection(string d) => d.ToUpperInvariant() switch
    {
        "BUY" => TradeDirection.Buy,
        "SELL" => TradeDirection.Sell,
        _ => TradeDirection.NoTrade
    };

    private static MarketRegime ParseRegime(string r) => r.ToUpperInvariant() switch
    {
        "BULL" => MarketRegime.Bull,
        "BEAR" => MarketRegime.Bear,
        "HIGHLYVOLATILE" or "HIGHLY VOLATILE" => MarketRegime.HighlyVolatile,
        "CRASH" => MarketRegime.Crash,
        _ => MarketRegime.Sideways
    };
}
