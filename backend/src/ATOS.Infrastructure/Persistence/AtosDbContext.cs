using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Infrastructure.Persistence;

public class AtosDbContext : DbContext, IAtosDbContext
{
    public AtosDbContext(DbContextOptions<AtosDbContext> options) : base(options) { }

    public DbSet<SystemEvent> SystemEvents => Set<SystemEvent>();
    public DbSet<MarketCandle> MarketCandles => Set<MarketCandle>();
    public DbSet<MarketQuoteSnapshot> MarketQuotes => Set<MarketQuoteSnapshot>();
    public DbSet<NewsArticle> NewsArticles => Set<NewsArticle>();
    public DbSet<TradeDecision> TradeDecisions => Set<TradeDecision>();
    public DbSet<TradeOrder> TradeOrders => Set<TradeOrder>();
    public DbSet<Position> Positions => Set<Position>();
    public DbSet<TradeLearningRecord> TradeLearningRecords => Set<TradeLearningRecord>();
    public DbSet<AgentState> AgentStates => Set<AgentState>();
    public DbSet<DataSourceState> DataSourceStates => Set<DataSourceState>();
    public DbSet<SystemSettings> SystemSettings => Set<SystemSettings>();
    public DbSet<DailySessionSummary> DailySessions => Set<DailySessionSummary>();
    public DbSet<TradeLedgerEntry> TradeLedgers => Set<TradeLedgerEntry>();
    public DbSet<MarketCloseReport> MarketCloseReports => Set<MarketCloseReport>();
    public DbSet<BackgroundServiceHealth> BackgroundServiceHealths => Set<BackgroundServiceHealth>();
    public DbSet<MarketMemoryRecord> MarketMemories => Set<MarketMemoryRecord>();
    public DbSet<DiscoveredPattern> DiscoveredPatterns => Set<DiscoveredPattern>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<SystemEvent>(e =>
        {
            e.HasIndex(x => x.TimestampUtc);
            e.HasIndex(x => x.TradingDate);
            e.HasIndex(x => x.Category);
        });

        modelBuilder.Entity<MarketCandle>(e =>
        {
            e.HasIndex(x => new { x.Symbol, x.Timeframe, x.TimestampUtc });
        });

        modelBuilder.Entity<MarketQuoteSnapshot>(e =>
        {
            e.HasIndex(x => x.Symbol).IsUnique();
        });

        modelBuilder.Entity<AgentState>(e =>
        {
            e.HasIndex(x => x.AgentName).IsUnique();
        });

        modelBuilder.Entity<DataSourceState>(e =>
        {
            e.HasIndex(x => x.SourceName).IsUnique();
        });

        modelBuilder.Entity<DailySessionSummary>(e =>
        {
            e.HasIndex(x => x.TradingDate).IsUnique();
        });

        modelBuilder.Entity<TradeLedgerEntry>(e =>
        {
            e.HasIndex(x => x.Symbol);
            e.HasIndex(x => x.SellTimeUtc);
            e.HasIndex(x => x.Sector);
        });

        modelBuilder.Entity<BackgroundServiceHealth>(e =>
        {
            e.HasIndex(x => x.ServiceName).IsUnique();
        });

        modelBuilder.Entity<MarketMemoryRecord>(e =>
        {
            e.HasIndex(x => x.Symbol);
            e.HasIndex(x => x.MoveCategory);
            e.HasIndex(x => x.EventDate);
        });

        modelBuilder.Entity<DiscoveredPattern>(e =>
        {
            e.HasIndex(x => x.PatternName).IsUnique();
        });
    }
}
