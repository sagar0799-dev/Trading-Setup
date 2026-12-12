using System.Threading.Channels;
using ATOS.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ATOS.Infrastructure.EventBus;

/// <summary>
/// Channel-backed asynchronous Event Bus that routes incoming market/WebSocket events
/// immediately to subscribed agents (Technical, Volume, OrderFlow, Pattern, Portfolio, Risk, PositionMonitor).
/// </summary>
public sealed class InMemoryMarketEventBus : BackgroundService, IMarketEventBus
{
    private readonly Channel<MarketBusEvent> _channel = Channel.CreateUnbounded<MarketBusEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InMemoryMarketEventBus> _logger;
    private long _publishedCount;
    private long _dispatchedCount;

    public InMemoryMarketEventBus(IServiceScopeFactory scopeFactory, ILogger<InMemoryMarketEventBus> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public long PublishedEventsCount => Interlocked.Read(ref _publishedCount);
    public long DispatchedHandlersCount => Interlocked.Read(ref _dispatchedCount);

    public ValueTask PublishAsync(MarketBusEvent evt, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _publishedCount);
        return _channel.Writer.WriteAsync(evt, ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var evt in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var subscribers = scope.ServiceProvider.GetServices<IMarketEventSubscriber>()
                    .Where(s => s.SubscribedEventTypes.Contains(evt.EventType))
                    .ToList();

                foreach (var sub in subscribers)
                {
                    try
                    {
                        await sub.HandleAsync(evt, stoppingToken);
                        Interlocked.Increment(ref _dispatchedCount);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[{CorrelationId}] EventBus subscriber {Subscriber} error for {EventType} ({Symbol})",
                            evt.CorrelationId, sub.SubscriberName, evt.EventType, evt.Symbol);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error in MarketEventBus dispatch loop.");
            }
        }
    }
}
