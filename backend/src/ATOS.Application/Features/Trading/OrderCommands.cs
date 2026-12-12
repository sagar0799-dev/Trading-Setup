using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Application.Features.Trading;

public sealed record PlaceManualOrderCommand(
    string Symbol,
    TradeDirection Direction,
    decimal EntryPrice,
    decimal StopLoss,
    decimal TargetPrice,
    decimal ConfidenceScore = 85m
) : IRequest<TradeOrder>;

public sealed class PlaceManualOrderCommandHandler : IRequestHandler<PlaceManualOrderCommand, TradeOrder>
{
    private readonly IAtosDbContext _db;
    private readonly IRiskManagementEngine _riskEngine;
    private readonly IShoonyaClient _shoonya;
    private readonly IEventStreamPublisher _events;

    public PlaceManualOrderCommandHandler(
        IAtosDbContext db,
        IRiskManagementEngine riskEngine,
        IShoonyaClient shoonya,
        IEventStreamPublisher events)
    {
        _db = db;
        _riskEngine = riskEngine;
        _shoonya = shoonya;
        _events = events;
    }

    public async Task<TradeOrder> Handle(PlaceManualOrderCommand request, CancellationToken ct)
    {
        var symbol = request.Symbol.Trim().ToUpperInvariant();
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
        if (settings.PaperTradingMode && !settings.PaperTradingStarted)
        {
            var notStartedOrder = new TradeOrder
            {
                Symbol = symbol,
                Direction = request.Direction,
                Quantity = 0,
                Price = request.EntryPrice,
                StopLoss = request.StopLoss,
                TargetPrice = request.TargetPrice,
                Status = OrderStatus.Rejected,
                RejectionReason = "Paper Trading is Not Started. Start Paper Trading first to execute virtual trades.",
                IsPaperTrade = true,
                RequestPayloadJson = System.Text.Json.JsonSerializer.Serialize(request),
                ResponsePayloadJson = System.Text.Json.JsonSerializer.Serialize(new { stat = "Not_Ok", emsg = "Paper Trading Not Started" })
            };
            _db.TradeOrders.Add(notStartedOrder);
            await _db.SaveChangesAsync(ct);
            await _events.BroadcastOrderAsync(notStartedOrder, ct);
            return notStartedOrder;
        }

        var risk = await _riskEngine.EvaluateTradeAsync(
            symbol, request.Direction, request.EntryPrice, request.StopLoss, request.TargetPrice, request.ConfidenceScore, ct);

        if (!risk.Allowed)
        {
            var rejectedOrder = new TradeOrder
            {
                Symbol = symbol,
                Direction = request.Direction,
                Quantity = 0,
                Price = request.EntryPrice,
                StopLoss = request.StopLoss,
                TargetPrice = request.TargetPrice,
                Status = OrderStatus.Rejected,
                RejectionReason = risk.Reason,
                IsPaperTrade = settings.PaperTradingMode,
                RequestPayloadJson = System.Text.Json.JsonSerializer.Serialize(request),
                ResponsePayloadJson = System.Text.Json.JsonSerializer.Serialize(new { stat = "Not_Ok", emsg = risk.Reason })
            };
            _db.TradeOrders.Add(rejectedOrder);
            await _db.SaveChangesAsync(ct);
            await _events.BroadcastOrderAsync(rejectedOrder, ct);
            await _events.PublishAsync(EventCategory.Risk, EventSeverity.Warning, "RiskManagementAgent",
                $"Order Blocked: {symbol}", risk.Reason, symbol, rejectedOrder, ct: ct);
            return rejectedOrder;
        }

        var shoonyaReq = new ShoonyaOrderRequest(
            symbol, "NSE", request.Direction, risk.RecommendedQuantity, "LIMIT", "I",
            request.EntryPrice, 0m, request.StopLoss, request.TargetPrice, settings.PaperTradingMode);

        var resp = await _shoonya.PlaceOrderAsync(shoonyaReq, ct);

        var order = new TradeOrder
        {
            Symbol = symbol,
            Direction = request.Direction,
            Quantity = risk.RecommendedQuantity,
            Price = resp.ExecutedPrice > 0 ? resp.ExecutedPrice : request.EntryPrice,
            StopLoss = request.StopLoss,
            TargetPrice = request.TargetPrice,
            Status = resp.Status,
            BrokerOrderId = resp.BrokerOrderId,
            RequestPayloadJson = resp.RequestPayloadJson,
            ResponsePayloadJson = resp.ResponsePayloadJson,
            RejectionReason = resp.ErrorMessage,
            IsPaperTrade = settings.PaperTradingMode
        };
        _db.TradeOrders.Add(order);

        if (resp.Success && resp.Status == OrderStatus.Filled)
        {
            _db.Positions.Add(new Position
            {
                Symbol = symbol,
                Side = request.Direction,
                Quantity = risk.RecommendedQuantity,
                AverageEntryPrice = order.Price,
                CurrentPrice = order.Price,
                StopLoss = request.StopLoss,
                TrailingStop = request.StopLoss,
                TargetPrice = request.TargetPrice,
                IsOpen = true
            });
            var (_, _, session) = await _riskEngine.CanTradeAsync(ct);
            session.TradesExecuted += 1;
        }

        await _db.SaveChangesAsync(ct);
        await _events.BroadcastOrderAsync(order, ct);
        await _events.PublishAsync(EventCategory.Order, resp.Success ? EventSeverity.Success : EventSeverity.Error,
            "ExecutionAgent", $"Manual Order {order.Status}: {symbol}",
            $"Order {order.BrokerOrderId} qty={order.Quantity} @ INR {order.Price:N2}", symbol, order, ct: ct);

        return order;
    }
}

public sealed record ClosePositionCommand(Guid PositionId, decimal? ExitPrice = null, string Reason = "Manual Exit") : IRequest<Position?>;

public sealed class ClosePositionCommandHandler : IRequestHandler<ClosePositionCommand, Position?>
{
    private readonly IAtosDbContext _db;
    private readonly IShoonyaClient _shoonya;
    private readonly IRiskManagementEngine _riskEngine;
    private readonly IEventStreamPublisher _events;
    private readonly PaperTradingOptions _paperOpts;
    private readonly PortfolioOptions _portfolioOpts;

    public ClosePositionCommandHandler(
        IAtosDbContext db,
        IShoonyaClient shoonya,
        IRiskManagementEngine riskEngine,
        IEventStreamPublisher events,
        IOptions<PaperTradingOptions> paperOpts,
        IOptions<PortfolioOptions> portfolioOpts)
    {
        _db = db;
        _shoonya = shoonya;
        _riskEngine = riskEngine;
        _events = events;
        _paperOpts = paperOpts.Value;
        _portfolioOpts = portfolioOpts.Value;
    }

    public async Task<Position?> Handle(ClosePositionCommand request, CancellationToken ct)
    {
        var pos = await _db.Positions.FirstOrDefaultAsync(p => p.Id == request.PositionId && p.IsOpen, ct);
        if (pos == null) return null;

        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
        var exitPrice = request.ExitPrice ?? pos.CurrentPrice;
        pos.CurrentPrice = exitPrice;
        var exitResp = await _shoonya.ExitPositionAsync(pos, ct);

        if (!settings.PaperTradingMode && !exitResp.Success)
        {
            var rejectedExit = new TradeOrder
            {
                Symbol = pos.Symbol,
                Direction = pos.Side == TradeDirection.Buy ? TradeDirection.Sell : TradeDirection.Buy,
                Quantity = pos.Quantity,
                Price = exitPrice,
                Status = OrderStatus.Rejected,
                BrokerOrderId = exitResp.BrokerOrderId,
                DecisionId = pos.DecisionId,
                IsPaperTrade = false,
                RejectionReason = exitResp.ErrorMessage ?? "Broker rejected exit order.",
                RequestPayloadJson = exitResp.RequestPayloadJson,
                ResponsePayloadJson = exitResp.ResponsePayloadJson
            };
            _db.TradeOrders.Add(rejectedExit);
            await _db.SaveChangesAsync(ct);
            await _events.BroadcastOrderAsync(rejectedExit, ct);
            await _events.PublishAsync(EventCategory.Order, EventSeverity.Error, "ExecutionAgent",
                $"Exit Order Rejected: {pos.Symbol}",
                $"{request.Reason} failed on broker: {rejectedExit.RejectionReason}",
                pos.Symbol, rejectedExit, ct: ct);
            return pos;
        }

        var actualExitPrice = !settings.PaperTradingMode && exitResp.ExecutedPrice > 0 ? exitResp.ExecutedPrice : exitPrice;
        var grossPnl = pos.Side == TradeDirection.Buy
            ? (actualExitPrice - pos.AverageEntryPrice) * pos.Quantity
            : (pos.AverageEntryPrice - actualExitPrice) * pos.Quantity;
        var turnover = (pos.AverageEntryPrice + actualExitPrice) * pos.Quantity;
        var brokerageAndTaxes = Math.Round(turnover * ((_paperOpts.BrokeragePercent + _paperOpts.TaxesAndChargesPercent) / 100m), 2);
        var slippageCost = Math.Round(turnover * (_paperOpts.SlippagePercent / 100m), 2);
        var netPnl = Math.Round(grossPnl - brokerageAndTaxes - slippageCost, 2);
        var costBasis = pos.AverageEntryPrice * pos.Quantity;
        var pnlPercent = costBasis > 0 ? Math.Round((netPnl / costBasis) * 100m, 2) : 0m;

        pos.CurrentPrice = actualExitPrice;
        pos.RealizedPnl = netPnl;
        pos.UnrealizedPnl = 0m;
        pos.IsOpen = false;
        pos.ClosedAtUtc = DateTime.UtcNow;

        var exitOrder = new TradeOrder
        {
            Symbol = pos.Symbol,
            Direction = pos.Side == TradeDirection.Buy ? TradeDirection.Sell : TradeDirection.Buy,
            Quantity = pos.Quantity,
            Price = actualExitPrice,
            Status = OrderStatus.Filled,
            BrokerOrderId = string.IsNullOrWhiteSpace(exitResp.BrokerOrderId)
                ? $"EXIT-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}"
                : exitResp.BrokerOrderId,
            DecisionId = pos.DecisionId,
            IsPaperTrade = settings.PaperTradingMode,
            RequestPayloadJson = string.IsNullOrWhiteSpace(exitResp.RequestPayloadJson)
                ? System.Text.Json.JsonSerializer.Serialize(new { pos.Symbol, ExitPrice = actualExitPrice, request.Reason })
                : exitResp.RequestPayloadJson,
            ResponsePayloadJson = string.IsNullOrWhiteSpace(exitResp.ResponsePayloadJson)
                ? System.Text.Json.JsonSerializer.Serialize(new { stat = "Ok", pnl = pos.RealizedPnl })
                : exitResp.ResponsePayloadJson
        };
        _db.TradeOrders.Add(exitOrder);

        var (_, _, session) = await _riskEngine.CanTradeAsync(ct);
        session.RealizedPnl += pos.RealizedPnl;
        if (pos.RealizedPnl > 0) session.WinningTrades += 1;
        else if (pos.RealizedPnl < 0) session.LosingTrades += 1;

        var linkedDecision = pos.DecisionId.HasValue
            ? await _db.TradeDecisions.FirstOrDefaultAsync(d => d.Id == pos.DecisionId.Value, ct)
            : null;

        var outcome = pos.RealizedPnl > 0 ? "WIN" : pos.RealizedPnl < 0 ? "LOSS" : "BREAKEVEN";
        var learning = new TradeLearningRecord
        {
            OrderId = exitOrder.Id,
            DecisionId = pos.DecisionId,
            Symbol = pos.Symbol,
            Direction = pos.Side.ToString().ToUpperInvariant(),
            EntryPrice = pos.AverageEntryPrice,
            ExitPrice = actualExitPrice,
            Quantity = pos.Quantity,
            Pnl = pos.RealizedPnl,
            PnlPercent = pnlPercent,
            Outcome = outcome,
            WhyTaken = linkedDecision?.HumanExplanation ?? request.Reason,
            IndicatorsJson = linkedDecision?.IndicatorsSnapshotJson ?? "{}",
            MarketRegime = linkedDecision?.MarketRegime.ToString() ?? "Sideways",
            AiReasoning = linkedDecision?.PatternMatchSummary ?? "Executed with strict bracket controls.",
            LessonsLearned = outcome == "WIN"
                ? $"Setup validated in {linkedDecision?.MarketRegime.ToString() ?? "current"} regime. Reinforce factor weights for Volume ({linkedDecision?.VolumeScore:N0}) and Technical ({linkedDecision?.TechnicalScore:N0})."
                : $"Position closed with loss ({pnlPercent:N2}%). Review volume confirmation and regime alignment before similar entries."
        };
        _db.TradeLearningRecords.Add(learning);

        var latestNews = await _db.NewsArticles
            .Where(n => n.Symbol == pos.Symbol || n.Symbol == null)
            .OrderByDescending(n => n.PublishedAtUtc)
            .FirstOrDefaultAsync(ct);

        var sector = _portfolioOpts.SymbolSectors.TryGetValue(pos.Symbol, out var sec) ? sec : "Diversified";
        var ledgerEntry = new TradeLedgerEntry
        {
            TradeCode = $"TRD-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            Symbol = pos.Symbol,
            Sector = sector,
            Direction = pos.Side.ToString().ToUpperInvariant(),
            BuyTimeUtc = pos.OpenedAtUtc,
            SellTimeUtc = pos.ClosedAtUtc ?? DateTime.UtcNow,
            Quantity = pos.Quantity,
            EntryPrice = pos.AverageEntryPrice,
            ExitPrice = actualExitPrice,
            GrossPnl = Math.Round(grossPnl, 2),
            BrokerageAndTaxes = brokerageAndTaxes,
            SlippageCost = slippageCost,
            NetPnl = netPnl,
            ReturnPercent = pnlPercent,
            HoldingMinutes = Math.Round(((pos.ClosedAtUtc ?? DateTime.UtcNow) - pos.OpenedAtUtc).TotalMinutes, 1),
            AiConfidence = linkedDecision?.FinalScore ?? 75m,
            StrategyUsed = settings.ActiveStrategy,
            NewsSentiment = latestNews?.Sentiment ?? "Neutral",
            TechnicalSignals = linkedDecision?.IndicatorsSnapshotJson ?? "{}",
            RiskScore = linkedDecision?.RiskRewardScore ?? 80m,
            ExitReason = request.Reason,
            IsPaperTrade = settings.PaperTradingMode
        };
        _db.TradeLedgers.Add(ledgerEntry);

        await _db.SaveChangesAsync(ct);
        await _events.BroadcastOrderAsync(exitOrder, ct);
        await _events.PublishAsync(EventCategory.Position, pos.RealizedPnl >= 0 ? EventSeverity.Success : EventSeverity.Warning,
            "ExecutionAgent", $"Position Closed: {pos.Symbol}",
            $"{request.Reason}. Exit @ INR {actualExitPrice:N2}, Realized P&L: INR {pos.RealizedPnl:N2} ({pnlPercent:N2}%).",
            pos.Symbol, new { pos.Symbol, pos.RealizedPnl, pnlPercent }, ct: ct);

        await _events.PublishAsync(EventCategory.Learning, EventSeverity.Info, "LearningAgent",
            $"Trade Memorized: {pos.Symbol} ({outcome})", learning.LessonsLearned, pos.Symbol, learning, ct: ct);

        // Re-evaluate daily loss / target gates after realizing PnL
        await _riskEngine.CanTradeAsync(ct);

        return pos;
    }
}

public sealed record ToggleKillSwitchCommand(bool Activate, string Reason = "Operator Override") : IRequest<bool>;

public sealed class ToggleKillSwitchCommandHandler : IRequestHandler<ToggleKillSwitchCommand, bool>
{
    private readonly IRiskManagementEngine _riskEngine;

    public ToggleKillSwitchCommandHandler(IRiskManagementEngine riskEngine) => _riskEngine = riskEngine;

    public async Task<bool> Handle(ToggleKillSwitchCommand request, CancellationToken ct)
    {
        if (request.Activate)
            await _riskEngine.ActivateKillSwitchAsync(request.Reason, ct);
        else
            await _riskEngine.DeactivateKillSwitchAsync(ct);

        return request.Activate;
    }
}

public sealed record ToggleAutoTradingCommand(bool Enable) : IRequest<SystemSettings>;

public sealed class ToggleAutoTradingCommandHandler : IRequestHandler<ToggleAutoTradingCommand, SystemSettings>
{
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;

    public ToggleAutoTradingCommandHandler(IAtosDbContext db, IEventStreamPublisher events)
    {
        _db = db;
        _events = events;
    }

    public async Task<SystemSettings> Handle(ToggleAutoTradingCommand request, CancellationToken ct)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings == null)
        {
            settings = new SystemSettings();
            _db.SystemSettings.Add(settings);
        }

        settings.AutoTradingEnabled = request.Enable;
        if (request.Enable && settings.PaperTradingMode && !settings.PaperTradingStarted)
        {
            settings.PaperTradingStarted = true;
            settings.PaperTradingStartedAtUtc = DateTime.UtcNow;
        }
        settings.UpdatedAtUtc = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        await _events.PublishAsync(
            EventCategory.System,
            request.Enable ? EventSeverity.Success : EventSeverity.Info,
            "AutoTradingEngine",
            request.Enable ? "Autonomous Auto-Trading Enabled" : "Autonomous Auto-Trading Paused",
            request.Enable
                ? $"Autonomous Buy/Sell scanner enabled via {settings.ActiveBroker} ({(settings.PaperTradingMode ? "Paper Simulation" : "Live Orders")})."
                : "Autonomous entry execution paused by operator. Open positions remain SL/Target protected.",
            ct: ct);

        return settings;
    }
}
