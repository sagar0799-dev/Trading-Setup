using ATOS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Application.Interfaces;

public interface IAtosDbContext
{
    DbSet<SystemEvent> SystemEvents { get; }
    DbSet<MarketCandle> MarketCandles { get; }
    DbSet<MarketQuoteSnapshot> MarketQuotes { get; }
    DbSet<NewsArticle> NewsArticles { get; }
    DbSet<TradeDecision> TradeDecisions { get; }
    DbSet<TradeOrder> TradeOrders { get; }
    DbSet<Position> Positions { get; }
    DbSet<TradeLearningRecord> TradeLearningRecords { get; }
    DbSet<AgentState> AgentStates { get; }
    DbSet<DataSourceState> DataSourceStates { get; }
    DbSet<SystemSettings> SystemSettings { get; }
    DbSet<DailySessionSummary> DailySessions { get; }
    DbSet<TradeLedgerEntry> TradeLedgers { get; }
    DbSet<MarketCloseReport> MarketCloseReports { get; }
    DbSet<BackgroundServiceHealth> BackgroundServiceHealths { get; }
    DbSet<MarketMemoryRecord> MarketMemories { get; }
    DbSet<DiscoveredPattern> DiscoveredPatterns { get; }
    DbSet<DailyWinnerRecord> DailyWinners { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
