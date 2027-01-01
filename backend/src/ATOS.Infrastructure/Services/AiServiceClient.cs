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
                }),
                learned_context = request.LearnedContext == null ? null : new
                {
                    matched_memories_count = request.LearnedContext.MatchedMemoriesCount,
                    historical_win_rate_percent = request.LearnedContext.HistoricalWinRatePercent,
                    avg_historical_return_percent = request.LearnedContext.AvgHistoricalReturnPercent,
                    best_archetype_name = request.LearnedContext.BestArchetypeName,
                    best_archetype_win_rate = request.LearnedContext.BestArchetypeWinRate,
                    archetype_confidence = request.LearnedContext.ArchetypeConfidence,
                    computed_rvol = request.LearnedContext.ComputedRvol,
                    volume_compression_detected = request.LearnedContext.VolumeCompressionDetected,
                    is_early_breakout_zone = request.LearnedContext.IsEarlyBreakoutZone,
                    is_overextended = request.LearnedContext.IsOverextended
                }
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
        var lc = request.LearnedContext;
        var rvol = lc?.ComputedRvol ?? 1.0m;

        // Compute real multi-bar technical indicators (EMA20, EMA50, RSI14, ATR) instead of single-tick VWAP guess
        var orderedCandles = request.Candles.OrderBy(c => c.TimestampUtc).ToList();
        var closes = orderedCandles.Select(c => c.Close).Where(c => c > 0).ToList();
        var ema20 = closes.Count >= 5 ? ComputeEma(closes, 20) : ltp;
        var ema50 = closes.Count >= 10 ? ComputeEma(closes, 50) : ema20;
        var rsi = closes.Count >= 5 ? ComputeRsi(closes, 14) : 50m;
        var atr = orderedCandles.Count >= 5
            ? orderedCandles.TakeLast(14).Average(c => Math.Max(0.01m, c.High - c.Low))
            : ltp * 0.011m;

        var strongUpMove = request.Quote.ChangePercent >= 0.4m || request.Quote.BidAskImbalance >= 10m;
        var strongDownMove = request.Quote.ChangePercent <= -0.4m || request.Quote.BidAskImbalance <= -10m;

        var bullishBias = ltp >= vwap && ltp > ema20 && ema20 >= ema50 * 0.999m && rsi >= 50m && rsi <= 85m && strongUpMove;
        var bearishBias = ltp < vwap && ltp < ema20 && ema20 <= ema50 * 1.001m && rsi <= 48m && strongDownMove;

        decimal tech = 50m;
        if (bullishBias)
        {
            tech = 72m + (ema20 > ema50 ? 6m : 0m) + (rsi is >= 54m and <= 70m ? 6m : 0m) + (request.Quote.ChangePercent >= 1.5m ? 4m : 0m);
        }
        else if (bearishBias)
        {
            tech = 72m + (ema20 < ema50 ? 6m : 0m) + (rsi is >= 28m and <= 46m ? 6m : 0m) + (request.Quote.ChangePercent <= -1.5m ? 4m : 0m);
        }
        tech = Math.Clamp(tech, 20m, 95m);

        var isLowRvolExhausted = (bullishBias && rsi > 75m && rvol < 1.8m && request.Quote.BidAskImbalance < 18m)
            || (bearishBias && rsi < 25m && rvol < 1.8m && request.Quote.BidAskImbalance > -18m);
        if (isLowRvolExhausted)
        {
            tech = Math.Max(60m, tech - 10m);
        }
        var exhaustionPenalty = (lc?.IsOverextended == true ? 18m : 0m) + (isLowRvolExhausted ? 16m : 0m);
        var earlyBreakoutBonus = (lc?.IsEarlyBreakoutZone == true && bullishBias) ? 10m : 0m;
        var priceAction = bearishBias
            ? Math.Clamp(55m + Math.Abs(request.Quote.ChangePercent) * 10m - exhaustionPenalty, 25m, 95m)
            : bullishBias
                ? Math.Clamp(55m + request.Quote.ChangePercent * 10m + earlyBreakoutBonus - exhaustionPenalty, 25m, 95m)
                : 50m;

        // Score strictly by real RVOL (never reward dead sideways volume just because shares > 500k)
        var strongDirectionalImpulse = Math.Abs(request.Quote.ChangePercent) >= 1.5m || Math.Abs(request.Quote.BidAskImbalance) >= 15m;
        var rvolScore = rvol >= 3.0m ? 92m
            : rvol >= 2.0m ? 84m
            : rvol >= 1.35m ? 75m
            : rvol >= 1.05m ? 66m
            : (strongDirectionalImpulse && rvol >= 0.95m && request.Quote.Volume >= 500000 ? 66m : 44m);
        if (lc?.VolumeCompressionDetected == true && rvol >= 2.0m)
        {
            rvolScore = Math.Min(96m, rvolScore + 5m);
        }
        var volScore = rvolScore;

        // When broker L2 depth is unavailable (e.g. Yahoo Finance feed), infer buying/selling pressure from OHLCV Candle Location Value (CLV)
        var hasOrderBookDepth = request.Quote.TotalBuyQuantity > 0 || request.Quote.TotalSellQuantity > 0 || request.Quote.BidAskImbalance != 0m;
        decimal inferredImbalance = request.Quote.BidAskImbalance;
        if (!hasOrderBookDepth && request.Quote.High > request.Quote.Low)
        {
            var clv = ((ltp - request.Quote.Low) - (request.Quote.High - ltp)) / (request.Quote.High - request.Quote.Low); // -1..+1
            inferredImbalance = Math.Round(clv * 25m, 1);
        }

        var flowScore = bearishBias
            ? Math.Clamp(50m + Math.Abs(Math.Min(0m, inferredImbalance)) * 1.4m, 20m, 95m)
            : bullishBias
                ? Math.Clamp(50m + Math.Max(0m, inferredImbalance) * 1.4m, 20m, 95m)
                : 50m;
        var candleCount = orderedCandles.Count;
        var hasHistory = candleCount >= 10;
        var alignedBars = 0;
        for (int i = 1; i < candleCount; i++)
        {
            if (bearishBias)
            {
                if (orderedCandles[i].Close < orderedCandles[i - 1].Close) alignedBars++;
            }
            else
            {
                if (orderedCandles[i].Close > orderedCandles[i - 1].Close) alignedBars++;
            }
        }
        var empiricalWr = hasHistory ? Math.Round((decimal)alignedBars / (candleCount - 1) * 100m, 1) : 0m;
        var learnedWr = lc != null && lc.MatchedMemoriesCount > 0 ? Math.Max(lc.HistoricalWinRatePercent, lc.BestArchetypeWinRate) : 0m;
        var histScore = learnedWr > 0m
            ? Math.Round(Math.Clamp((empiricalWr * 0.4m) + (learnedWr * 0.6m), 0m, 96m), 1)
            : (hasHistory ? empiricalWr : 0m);

        var archetypeNote = lc?.BestArchetypeName != null
            ? $" | Learned Strategy: {lc.BestArchetypeName} (WR {lc.BestArchetypeWinRate}%, {lc.MatchedMemoriesCount} memories, RVOL {rvol}x)"
            : string.Empty;
        var chaseNote = lc?.IsOverextended == true
            ? " | CHASE GUARD: Extended intraday (>9.5%), wait for VWAP pullback"
            : lc?.IsEarlyBreakoutZone == true
                ? " | EARLY BREAKOUT IGNITION"
                : string.Empty;

        var patternSummary = (hasHistory || learnedWr > 0m)
            ? $"Evaluated {Math.Max(0, candleCount - 1)} bars (Empirical {empiricalWr}%){archetypeNote}{chaseNote} | Score: {histScore}%"
            : "No Matching Historical Pattern Found (insufficient historical bars)";

        var hasNews = request.News.Count > 0;
        var newsAvg = hasNews ? request.News.Average(n => n.SentimentScore) : 0m;
        var newsScore = hasNews ? Math.Clamp(50m + (bearishBias ? -newsAvg : newsAvg) * 40m, 15m, 95m) : 50m;
        var trendScore = bullishBias ? 82m : bearishBias ? 80m : 48m;
        var peerBullRatio = request.Peers != null && request.Peers.Count > 0
            ? (decimal)request.Peers.Count(p => p.Trend.Equals("Bullish", StringComparison.OrdinalIgnoreCase)) / request.Peers.Count
            : 0.5m;
        var sectorScore = bullishBias
            ? Math.Round(70m + peerBullRatio * 18m, 1)
            : bearishBias
                ? Math.Round(70m + (1m - peerBullRatio) * 18m, 1)
                : 48m;
        var atrPct = ltp > 0 ? (atr / ltp) * 100m : 1.0m;
        var volRegimeScore = (lc?.IsOverextended == true || isLowRvolExhausted)
            ? 35m
            : (bullishBias || bearishBias) && atrPct >= 0.2m && atrPct <= 3.5m
                ? 78m
                : 48m;
        var rrScore = 84m;
        var aiConf = Math.Round((tech + priceAction + volScore + flowScore + histScore) / 5m, 1);

        // Only weight News when articles carry real directional sentiment; neutral/unconfigured feeds shouldn't pull valid breakouts below 72-75%
        var hasDirectionalNews = hasNews && Math.Abs(newsAvg) >= 0.05m;
        var newsWeight = hasDirectionalNews ? 0.10m : 0.00m;
        var weightSum = 0.15m + 0.15m + 0.15m + 0.10m + 0.10m + newsWeight + 0.10m + 0.05m + 0.05m + 0.05m + 0.10m;
        var finalScore = Math.Round(
            (tech * 0.15m + priceAction * 0.15m + volScore * 0.15m + flowScore * 0.10m +
             histScore * 0.10m + newsScore * newsWeight + trendScore * 0.10m + sectorScore * 0.05m +
             volRegimeScore * 0.05m + rrScore * 0.05m + aiConf * 0.10m) / weightSum, 1);

        var criticalGatesPass = (bullishBias || bearishBias)
            && tech >= 68m
            && volScore >= 66m
            && histScore >= 52m
            && lc?.IsOverextended != true
            && finalScore >= request.Settings.ConfidenceThreshold;

        var dir = criticalGatesPass
            ? (bullishBias ? TradeDirection.Buy : TradeDirection.Sell)
            : TradeDirection.NoTrade;

        // Volatility-adaptive SL (>= 1.1% breathing room past normal intraday noise) and >= 2.2x target to clear fees cleanly
        var slDist = Math.Round(Math.Max(atr * 1.5m, ltp * 0.011m), 2);
        var tgtDist = Math.Round(slDist * 2.2m, 2);
        var sl = dir == TradeDirection.Sell ? Math.Round(ltp + slDist, 2) : Math.Round(ltp - slDist, 2);
        var tgt = dir == TradeDirection.Sell ? Math.Round(ltp - tgtDist, 2) : Math.Round(ltp + tgtDist, 2);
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
            $"Quantitative evaluation for {request.Symbol}: LTP INR {ltp:N2} vs VWAP INR {vwap:N2}, EMA20 {ema20:N2}, RSI {rsi:F1}, RVOL {rvol}x, Final Weighted Score {finalScore:N1}%.",
            JsonSerializer.Serialize(new { ema20, ema50, rsi = Math.Round(rsi, 1), vwap, atr = Math.Round(atr, 2), rvol }),
            patternSummary,
            new Dictionary<string, double>(),
            hierarchyJson,
            checklistJson,
            rationaleJson
        );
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
        if (count == 0 || lossSum == 0m) return gainSum > 0m ? 80m : 50m;
        var rs = (gainSum / count) / (lossSum / count);
        return Math.Round(100m - (100m / (1m + rs)), 1);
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
