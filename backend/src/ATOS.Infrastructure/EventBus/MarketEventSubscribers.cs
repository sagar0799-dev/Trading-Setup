using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.EventBus;

/// <summary>
/// Reactive subscribers wired onto the Market Event Bus so incoming ticks trigger immediate
/// position monitoring, order-flow/volume evaluation, and significant-move intelligence.
/// </summary>
public sealed class ReactivePositionMonitorSubscriber : IMarketEventSubscriber
{
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;

    public ReactivePositionMonitorSubscriber(IAtosDbContext db, IEventStreamPublisher events)
    {
        _db = db;
        _events = events;
    }

    public string SubscriberName => "PositionMonitorSubscriber";
    public IReadOnlyCollection<MarketEventType> SubscribedEventTypes => new[] { MarketEventType.MarketTick, MarketEventType.MarketDepth };

    public async Task HandleAsync(MarketBusEvent evt, CancellationToken ct = default)
    {
        if (evt.Quote == null) return;
        var pos = await _db.Positions.FirstOrDefaultAsync(p => p.IsOpen && p.Symbol == evt.Symbol, ct);
        if (pos == null) return;

        pos.CurrentPrice = evt.Quote.Ltp;
        pos.UnrealizedPnl = pos.Side == TradeDirection.Buy
            ? Math.Round((evt.Quote.Ltp - pos.AverageEntryPrice) * pos.Quantity, 2)
            : Math.Round((pos.AverageEntryPrice - evt.Quote.Ltp) * pos.Quantity, 2);

        await _db.SaveChangesAsync(ct);
    }
}

public sealed class ReactiveOrderFlowVolumeSubscriber : IMarketEventSubscriber
{
    private readonly IAtosDbContext _db;
    private readonly IMarketIntelligenceEngine _intelligence;

    public ReactiveOrderFlowVolumeSubscriber(IAtosDbContext db, IMarketIntelligenceEngine intelligence)
    {
        _db = db;
        _intelligence = intelligence;
    }

    public string SubscriberName => "OrderFlowAndIntelligenceSubscriber";
    public IReadOnlyCollection<MarketEventType> SubscribedEventTypes => new[] { MarketEventType.MarketTick, MarketEventType.NewsReceived };

    public async Task HandleAsync(MarketBusEvent evt, CancellationToken ct = default)
    {
        if (evt.Quote == null) return;
        await _intelligence.EvaluateQuoteMoveAsync(evt.Quote, evt.CorrelationId, ct);
    }
}

/// <summary>
/// Shoonya WebSocket streaming client (NorenWSTP) emitting live ticks directly onto IMarketEventBus.
/// </summary>
public sealed class ShoonyaWebSocketClient
{
    private readonly IMarketEventBus _bus;
    private readonly MarketIntelligenceOptions _intelOpts;
    private readonly ILogger<ShoonyaWebSocketClient> _logger;

    public ShoonyaWebSocketClient(
        IMarketEventBus bus,
        IOptions<MarketIntelligenceOptions> intelOpts,
        ILogger<ShoonyaWebSocketClient> logger)
    {
        _bus = bus;
        _intelOpts = intelOpts.Value;
        _logger = logger;
    }

    public async Task ConnectAndStreamAsync(string userId, string sessionToken, IReadOnlyList<string> symbols, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sessionToken) || sessionToken.StartsWith("PAPER-"))
        {
            return;
        }

        using var ws = new ClientWebSocket();
        try
        {
            await ws.ConnectAsync(new Uri(_intelOpts.ShoonyaWebSocketUrl), ct);
            var connectPayload = JsonSerializer.Serialize(new
            {
                t = "c",
                uid = userId,
                actid = userId,
                susertoken = sessionToken,
                source = "API"
            });
            await ws.SendAsync(Encoding.UTF8.GetBytes(connectPayload), WebSocketMessageType.Text, true, ct);

            var buffer = new byte[8192];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) break;
                var msg = Encoding.UTF8.GetString(buffer, 0, result.Count);
                using var doc = JsonDocument.Parse(msg);
                if (doc.RootElement.TryGetProperty("lp", out var lpProp) &&
                    decimal.TryParse(lpProp.GetString(), out var ltp) &&
                    doc.RootElement.TryGetProperty("ts", out var tsProp))
                {
                    var sym = (tsProp.GetString() ?? "").Replace("-EQ", "");
                    await _bus.PublishAsync(new MarketBusEvent(
                        MarketEventType.MarketTick,
                        sym,
                        DateTime.UtcNow,
                        Guid.NewGuid().ToString("N")[..12],
                        new MarketQuoteSnapshot { Symbol = sym, Ltp = ltp, UpdatedAtUtc = DateTime.UtcNow }
                    ), ct);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Shoonya WebSocket stream ended or unavailable.");
        }
    }
}
