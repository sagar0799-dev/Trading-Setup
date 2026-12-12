using ATOS.Domain.Entities;

namespace ATOS.Application.Interfaces;

public enum MarketEventType
{
    MarketTick = 0,
    MarketDepth = 1,
    OrderExecuted = 2,
    NewsReceived = 3,
    RegimeChanged = 4,
    SignificantMoveDetected = 5
}

public sealed record MarketBusEvent(
    MarketEventType EventType,
    string Symbol,
    DateTime TimestampUtc,
    string CorrelationId,
    MarketQuoteSnapshot? Quote = null,
    string? Summary = null
);

/// <summary>
/// Event-driven agent/service subscriber that receives only the MarketEventTypes it registers for.
/// </summary>
public interface IMarketEventSubscriber
{
    string SubscriberName { get; }
    IReadOnlyCollection<MarketEventType> SubscribedEventTypes { get; }
    Task HandleAsync(MarketBusEvent evt, CancellationToken ct = default);
}

/// <summary>
/// Asynchronous publish/subscribe Market Event Bus eliminating polling delays between agents.
/// </summary>
public interface IMarketEventBus
{
    long PublishedEventsCount { get; }
    long DispatchedHandlersCount { get; }
    ValueTask PublishAsync(MarketBusEvent evt, CancellationToken ct = default);
}
