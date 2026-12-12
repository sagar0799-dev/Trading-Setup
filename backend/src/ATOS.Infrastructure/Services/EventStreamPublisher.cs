using System.Text.Json;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.SignalR;
using Microsoft.AspNetCore.SignalR;

namespace ATOS.Infrastructure.Services;

public class EventStreamPublisher : IEventStreamPublisher
{
    private readonly IAtosDbContext _db;
    private readonly IHubContext<TradingHub> _hub;

    public EventStreamPublisher(IAtosDbContext db, IHubContext<TradingHub> hub)
    {
        _db = db;
        _hub = hub;
    }

    public async Task<SystemEvent> PublishAsync(
        EventCategory category,
        EventSeverity severity,
        string source,
        string title,
        string message,
        string? symbol = null,
        object? payload = null,
        string? correlationId = null,
        CancellationToken ct = default)
    {
        var istNow = DateTime.UtcNow.AddHours(5.5);
        var evt = new SystemEvent
        {
            TimestampUtc = DateTime.UtcNow,
            TradingDate = istNow.ToString("yyyy-MM-dd"),
            IstTimeDisplay = istNow.ToString("HH:mm:ss"),
            Category = category,
            Severity = severity,
            Source = source,
            Symbol = symbol?.ToUpperInvariant(),
            Title = title,
            Message = message,
            PayloadJson = payload != null ? JsonSerializer.Serialize(payload) : null,
            CorrelationId = correlationId
        };

        _db.SystemEvents.Add(evt);
        await _db.SaveChangesAsync(ct);

        await _hub.Clients.All.SendAsync("SystemEvent", evt, ct);
        return evt;
    }

    public Task BroadcastQuoteAsync(MarketQuoteSnapshot quote, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync("MarketQuote", quote, ct);

    public Task BroadcastAgentStateAsync(AgentState agent, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync("AgentState", agent, ct);

    public Task BroadcastDecisionAsync(TradeDecision decision, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync("TradeDecision", decision, ct);

    public Task BroadcastOrderAsync(TradeOrder order, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync("TradeOrder", order, ct);
}
