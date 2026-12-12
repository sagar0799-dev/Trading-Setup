using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Application.Features.Trading;

public sealed record RunSymbolAnalysisCommand(string Symbol, bool ExecuteIfApproved = true, bool IsAutonomous = true) : IRequest<TradeDecision>;

public sealed class RunSymbolAnalysisCommandHandler : IRequestHandler<RunSymbolAnalysisCommand, TradeDecision>
{
    private readonly IAtosDbContext _db;
    private readonly IMarketDataCollector _collector;
    private readonly IAiServiceClient _aiClient;
    private readonly IRiskManagementEngine _riskEngine;
    private readonly IShoonyaClient _shoonya;
    private readonly IEventStreamPublisher _events;
    private readonly ISender _sender;
    private readonly TradingDefaultsOptions _defaults;
    private readonly MonitoringOptions _monitoringOpts;

    public RunSymbolAnalysisCommandHandler(
        IAtosDbContext db,
        IMarketDataCollector collector,
        IAiServiceClient aiClient,
        IRiskManagementEngine riskEngine,
        IShoonyaClient shoonya,
        IEventStreamPublisher events,
        ISender sender,
        IOptions<TradingDefaultsOptions> defaults,
        IOptions<MonitoringOptions> monitoringOpts)
    {
        _db = db;
        _collector = collector;
        _aiClient = aiClient;
        _riskEngine = riskEngine;
        _shoonya = shoonya;
        _events = events;
        _sender = sender;
        _defaults = defaults.Value;
        _monitoringOpts = monitoringOpts.Value;
    }

    public async Task<TradeDecision> Handle(RunSymbolAnalysisCommand request, CancellationToken ct)
    {
        var symbol = request.Symbol.Trim().ToUpperInvariant();
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();

        var quote = await _db.MarketQuotes.FirstOrDefaultAsync(q => q.Symbol == symbol, ct);
        if (quote == null)
        {
            await _collector.RefreshQuotesAsync(persistToDb: true, ct);
            quote = await _db.MarketQuotes.FirstOrDefaultAsync(q => q.Symbol == symbol, ct)
                ?? throw new InvalidOperationException($"Symbol {symbol} not found in market feed.");
        }

        var candles = await _collector.GetOrFetchHistoricalCandlesAsync(symbol, _defaults.DefaultTimeframe, _defaults.AnalysisCandleCount, ct);
        var news = await _db.NewsArticles
            .Where(n => n.Symbol == symbol || n.Symbol == null)
            .OrderByDescending(n => n.PublishedAtUtc)
            .Take(_defaults.RecentNewsLimit)
            .ToListAsync(ct);

        var peerQuotes = await _db.MarketQuotes
            .Where(q => q.Symbol != symbol)
            .Select(q => new PeerSnapshot(q.Symbol, q.LatestAiScore, q.Trend))
            .ToListAsync(ct);
        var peers = peerQuotes.OrderByDescending(q => q.Score).Take(_defaults.PeerComparisonCount).ToList();

        await _events.PublishAsync(EventCategory.Agent, EventSeverity.Info, "AIOrchestrator",
            $"Analyzing {symbol}", $"Running 9-step Decision Hierarchy & 11-point trader checklist for {symbol} at LTP INR {quote.Ltp:N2}.",
            symbol, new { quote.Ltp, quote.Volume, CandlesCount = candles.Count }, correlationId, ct);

        var aiResult = await _aiClient.AnalyzeSymbolAsync(new AiAnalysisRequest(symbol, quote, candles, news, settings, peers), ct);

        // Enforce strict confidence threshold -> NO TRADE if below threshold
        var effectiveDecision = aiResult.FinalScore >= settings.ConfidenceThreshold
            ? aiResult.Decision
            : TradeDirection.NoTrade;

        await _events.PublishAsync(EventCategory.Pattern, EventSeverity.Info, "HistoricalPatternAgent",
            $"Pattern Match: {symbol}", aiResult.PatternMatchSummary, symbol, null, correlationId, ct);

        // Non-bypassable Risk Management Engine Check
        var riskResult = await _riskEngine.EvaluateTradeAsync(
            symbol,
            effectiveDecision,
            aiResult.SuggestedEntry,
            aiResult.SuggestedStopLoss,
            aiResult.SuggestedTarget,
            aiResult.FinalScore,
            ct);

        var finalDecision = effectiveDecision == TradeDirection.NoTrade || !riskResult.Allowed
            ? TradeDirection.NoTrade
            : effectiveDecision;

        var decision = new TradeDecision
        {
            Symbol = symbol,
            TimestampUtc = DateTime.UtcNow,
            CurrentPrice = quote.Ltp,
            TechnicalScore = aiResult.TechnicalScore,
            PriceActionScore = aiResult.PriceActionScore,
            VolumeScore = aiResult.VolumeScore,
            OrderFlowScore = aiResult.OrderFlowScore,
            HistoricalScore = aiResult.HistoricalScore,
            NewsScore = aiResult.NewsScore,
            MarketTrendScore = aiResult.MarketTrendScore,
            SectorScore = aiResult.SectorScore,
            VolatilityScore = aiResult.VolatilityScore,
            RiskRewardScore = aiResult.RiskRewardScore,
            AiConfidenceScore = aiResult.AiConfidenceScore,
            FinalScore = aiResult.FinalScore,
            ConfidenceThreshold = settings.ConfidenceThreshold,
            Decision = finalDecision,
            MarketRegime = aiResult.MarketRegime,
            RiskApproved = riskResult.Allowed,
            RiskRejectionReason = riskResult.Allowed ? null : riskResult.Reason,
            SuggestedEntry = aiResult.SuggestedEntry,
            SuggestedStopLoss = aiResult.SuggestedStopLoss,
            SuggestedTarget = aiResult.SuggestedTarget,
            SuggestedQuantity = riskResult.RecommendedQuantity,
            HumanExplanation = finalDecision == TradeDirection.NoTrade
                ? $"{aiResult.HumanExplanation} | Risk/Gate Status: {riskResult.Reason}"
                : $"{aiResult.HumanExplanation} | {riskResult.Reason}",
            IndicatorsSnapshotJson = aiResult.IndicatorsSnapshotJson,
            PatternMatchSummary = aiResult.PatternMatchSummary,
            DecisionHierarchyJson = aiResult.DecisionHierarchyJson,
            TraderChecklistJson = aiResult.TraderChecklistJson,
            StructuredRationaleJson = aiResult.StructuredRationaleJson
        };

        _db.TradeDecisions.Add(decision);
        quote.LatestAiScore = decision.FinalScore;
        quote.LatestConfidence = decision.AiConfidenceScore;
        quote.LatestDecision = decision.Decision == TradeDirection.NoTrade ? "NO TRADE" : decision.Decision.ToString().ToUpperInvariant();
        quote.SuggestedEntry = decision.SuggestedEntry;
        quote.SuggestedStopLoss = decision.SuggestedStopLoss;
        quote.SuggestedTarget = decision.SuggestedTarget;
        quote.SuggestedQuantity = decision.SuggestedQuantity;
        quote.UpdatedAtUtc = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        await _events.BroadcastDecisionAsync(decision, ct);
        await _events.BroadcastQuoteAsync(quote, ct);

        await _events.PublishAsync(
            EventCategory.Decision,
            finalDecision == TradeDirection.NoTrade ? EventSeverity.Warning : EventSeverity.Success,
            "AIDecisionEngine",
            $"{symbol}: {(finalDecision == TradeDirection.NoTrade ? "NO TRADE" : finalDecision.ToString().ToUpperInvariant())}",
            $"Score {decision.FinalScore:N1}% (Threshold {settings.ConfidenceThreshold:N1}%). {riskResult.Reason}",
            symbol,
            new { decision.Id, decision.FinalScore, decision.Decision, decision.RiskApproved },
            correlationId,
            ct);

        var existingOpen = await _db.Positions.FirstOrDefaultAsync(p => p.Symbol == symbol && p.IsOpen, ct);
        var executionPermitted = request.ExecuteIfApproved
            && (!request.IsAutonomous || settings.AutoTradingEnabled)
            && !settings.KillSwitchActive
            && (!settings.PaperTradingMode || settings.PaperTradingStarted);

        if (executionPermitted && existingOpen != null)
        {
            if (_monitoringOpts.AutoExitOnAiReversal
                && effectiveDecision != TradeDirection.NoTrade
                && existingOpen.Side != effectiveDecision)
            {
                await _sender.Send(new ClosePositionCommand(existingOpen.Id, quote.Ltp, $"AI Signal Reversal ({existingOpen.Side} -> {effectiveDecision})"), ct);
            }
            return decision;
        }

        if (executionPermitted
            && existingOpen == null
            && finalDecision != TradeDirection.NoTrade
            && riskResult.Allowed)
        {
            await ExecuteOrderAsync(decision, settings, correlationId, ct);
        }

        return decision;
    }

    private async Task ExecuteOrderAsync(TradeDecision decision, SystemSettings settings, string correlationId, CancellationToken ct)
    {
        var exchange = string.IsNullOrWhiteSpace(_defaults.DefaultExchange) ? "NSE" : _defaults.DefaultExchange;
        var productType = string.IsNullOrWhiteSpace(_defaults.DefaultProductType) ? "I" : _defaults.DefaultProductType;
        var req = new ShoonyaOrderRequest(
            decision.Symbol,
            exchange,
            decision.Decision,
            decision.SuggestedQuantity,
            "LIMIT",
            productType,
            decision.SuggestedEntry,
            0m,
            decision.SuggestedStopLoss,
            decision.SuggestedTarget,
            settings.PaperTradingMode);

        await _events.PublishAsync(EventCategory.Order, EventSeverity.Info, "ExecutionAgent",
            $"{decision.Decision.ToString().ToUpperInvariant()} Order Sent: {decision.Symbol}",
            $"Sending {decision.Decision} order for {decision.SuggestedQuantity} qty @ INR {decision.SuggestedEntry:N2} via {settings.ActiveBroker} ({(settings.PaperTradingMode ? "Paper" : "Live")}).",
            decision.Symbol, req, correlationId, ct);

        var resp = await _shoonya.PlaceOrderAsync(req, ct);

        var order = new TradeOrder
        {
            Symbol = decision.Symbol,
            Exchange = exchange,
            Direction = decision.Decision,
            Quantity = decision.SuggestedQuantity,
            OrderType = "LIMIT",
            ProductType = productType,
            Price = resp.ExecutedPrice > 0 ? resp.ExecutedPrice : decision.SuggestedEntry,
            StopLoss = decision.SuggestedStopLoss,
            TargetPrice = decision.SuggestedTarget,
            Status = resp.Status,
            BrokerOrderId = resp.BrokerOrderId,
            RequestPayloadJson = resp.RequestPayloadJson,
            ResponsePayloadJson = resp.ResponsePayloadJson,
            RejectionReason = resp.ErrorMessage,
            DecisionId = decision.Id,
            IsPaperTrade = settings.PaperTradingMode
        };

        _db.TradeOrders.Add(order);

        if (resp.Success && resp.Status == OrderStatus.Filled)
        {
            var position = new Position
            {
                Symbol = decision.Symbol,
                Exchange = exchange,
                Side = decision.Decision,
                Quantity = decision.SuggestedQuantity,
                AverageEntryPrice = order.Price,
                CurrentPrice = order.Price,
                StopLoss = decision.SuggestedStopLoss,
                TrailingStop = decision.SuggestedStopLoss,
                TargetPrice = decision.SuggestedTarget,
                IsOpen = true,
                DecisionId = decision.Id
            };
            _db.Positions.Add(position);

            var (_, _, session) = await _riskEngine.CanTradeAsync(ct);
            session.TradesExecuted += 1;
        }

        await _db.SaveChangesAsync(ct);
        await _events.BroadcastOrderAsync(order, ct);

        await _events.PublishAsync(
            EventCategory.Order,
            resp.Success ? EventSeverity.Success : EventSeverity.Error,
            "ExecutionAgent",
            resp.Success ? $"Order Filled: {decision.Symbol}" : $"Order Rejected: {decision.Symbol}",
            resp.Success
                ? $"{settings.ActiveBroker} Order {resp.BrokerOrderId} FILLED at INR {order.Price:N2} (SL: {order.StopLoss:N2}, Target: {order.TargetPrice:N2})."
                : $"Order rejected: {resp.ErrorMessage}",
            decision.Symbol,
            new { order.Id, order.BrokerOrderId, order.Status, order.Price },
            correlationId,
            ct);
    }
}
