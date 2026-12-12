using ATOS.Application.Configuration;
using ATOS.Application.Features.Trading;
using ATOS.Application.Interfaces;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.BackgroundServices;

public class TradingLoopHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILogger<TradingLoopHostedService> _logger;

    public TradingLoopHostedService(
        IServiceScopeFactory scopeFactory,
        IOptions<TradingDefaultsOptions> defaults,
        ILogger<TradingLoopHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _defaults = defaults.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _defaults.StartupDelaySeconds)), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IAtosDbContext>();
                var collector = scope.ServiceProvider.GetRequiredService<IMarketDataCollector>();
                var events = scope.ServiceProvider.GetRequiredService<IEventStreamPublisher>();
                var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

                var quotes = await collector.RefreshQuotesAsync(stoppingToken);
                var openPositions = await db.Positions.Where(p => p.IsOpen).ToListAsync(stoppingToken);
                var trailDistFactor = 1m - (_defaults.TrailingStopDistancePercent / 100m);
                var activationFactor = 1m + (_defaults.TrailingStopActivationGainPercent / 100m);

                foreach (var pos in openPositions)
                {
                    var q = quotes.FirstOrDefault(x => x.Symbol == pos.Symbol);
                    if (q == null) continue;

                    pos.CurrentPrice = q.Ltp;
                    pos.UnrealizedPnl = pos.Side == TradeDirection.Buy
                        ? Math.Round((q.Ltp - pos.AverageEntryPrice) * pos.Quantity, 2)
                        : Math.Round((pos.AverageEntryPrice - q.Ltp) * pos.Quantity, 2);

                    if (pos.Side == TradeDirection.Buy)
                    {
                        var candidateTrail = Math.Round(q.Ltp * trailDistFactor, 2);
                        if (candidateTrail > pos.TrailingStop && q.Ltp > pos.AverageEntryPrice * activationFactor)
                        {
                            pos.TrailingStop = candidateTrail;
                            await events.PublishAsync(EventCategory.Position, EventSeverity.Info, "RiskManagementAgent",
                                $"Trailing Stop Updated: {pos.Symbol}",
                                $"Trailing SL raised to INR {pos.TrailingStop:N2} (LTP: INR {q.Ltp:N2}).",
                                pos.Symbol, ct: stoppingToken);
                        }

                        if (q.Ltp >= pos.TargetPrice)
                        {
                            await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Target Hit"), stoppingToken);
                        }
                        else if (q.Ltp <= pos.TrailingStop)
                        {
                            await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Trailing Stop Hit"), stoppingToken);
                        }
                    }
                    else
                    {
                        if (q.Ltp <= pos.TargetPrice)
                        {
                            await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Target Hit"), stoppingToken);
                        }
                        else if (q.Ltp >= pos.TrailingStop)
                        {
                            await mediator.Send(new ClosePositionCommand(pos.Id, q.Ltp, "Trailing Stop Hit"), stoppingToken);
                        }
                    }
                }

                // Update MarketDataAgent heartbeat
                var mda = await db.AgentStates.FirstOrDefaultAsync(a => a.AgentName == "MarketDataAgent", stoppingToken);
                if (mda != null)
                {
                    mda.LastExecutionUtc = DateTime.UtcNow;
                    mda.DataProcessedCount += quotes.Count;
                    await events.BroadcastAgentStateAsync(mda, stoppingToken);
                }

                await db.SaveChangesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error in background trading loop tick.");
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, _defaults.TradingLoopIntervalSeconds)), stoppingToken);
        }
    }
}
