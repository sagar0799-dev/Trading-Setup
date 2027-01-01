using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Infrastructure.Persistence;

public class AtosDbContext : DbContext, IAtosDbContext, IDataProtectionKeyContext
{
    private readonly ILiveRuntimeCache? _runtimeCache;

    public AtosDbContext(DbContextOptions<AtosDbContext> options, ILiveRuntimeCache? runtimeCache = null)
        : base(options)
    {
        _runtimeCache = runtimeCache;
    }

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
    public DbSet<DailyWinnerRecord> DailyWinners => Set<DailyWinnerRecord>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<decimal>().HavePrecision(18, 4);
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var settingsChanged = false;
        var positionsChanged = false;
        var sessionChanged = false;
        var memoryChanged = false;
        var newsChanged = false;
        List<MarketQuoteSnapshot>? changedQuotes = null;
        HashSet<string>? changedCandleSymbols = null;

        if (_runtimeCache != null)
        {
            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                    continue;

                switch (entry.Entity)
                {
                    case ATOS.Domain.Entities.SystemSettings:
                        settingsChanged = true;
                        break;
                    case Position:
                        positionsChanged = true;
                        break;
                    case DailySessionSummary:
                        sessionChanged = true;
                        break;
                    case MarketMemoryRecord:
                        memoryChanged = true;
                        break;
                    case NewsArticle:
                        newsChanged = true;
                        break;
                    case MarketQuoteSnapshot quote when entry.State != EntityState.Deleted:
                        changedQuotes ??= new List<MarketQuoteSnapshot>();
                        changedQuotes.Add(quote);
                        break;
                    case MarketCandle candle:
                        changedCandleSymbols ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        changedCandleSymbols.Add(candle.Symbol);
                        break;
                }
            }
        }

        var result = await base.SaveChangesAsync(cancellationToken);

        if (_runtimeCache != null)
        {
            if (settingsChanged || positionsChanged || sessionChanged || memoryChanged || newsChanged)
            {
                _runtimeCache.NotifyEntitiesSaved(settingsChanged, positionsChanged, sessionChanged, memoryChanged, newsChanged);
            }
            if (changedQuotes is { Count: > 0 })
            {
                _runtimeCache.UpsertQuotes(changedQuotes);
            }
            if (changedCandleSymbols is { Count: > 0 })
            {
                _runtimeCache.InvalidateCandles(changedCandleSymbols);
            }
        }

        return result;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<SystemEvent>(e =>
        {
            e.Property(x => x.TradingDate).HasMaxLength(20);
            e.Property(x => x.IstTimeDisplay).HasMaxLength(16);
            e.Property(x => x.Source).HasMaxLength(64);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasIndex(x => x.TimestampUtc);
            e.HasIndex(x => x.TradingDate);
            e.HasIndex(x => x.Category);
        });

        modelBuilder.Entity<MarketCandle>(e =>
        {
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Timeframe).HasMaxLength(16);
            e.HasIndex(x => new { x.Symbol, x.Timeframe, x.TimestampUtc });
        });

        modelBuilder.Entity<MarketQuoteSnapshot>(e =>
        {
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Exchange).HasMaxLength(16);
            e.Property(x => x.Trend).HasMaxLength(32);
            e.Property(x => x.LatestDecision).HasMaxLength(24);
            e.HasIndex(x => x.Symbol).IsUnique();
        });

        modelBuilder.Entity<AgentState>(e =>
        {
            e.Property(x => x.AgentName).HasMaxLength(100);
            e.HasIndex(x => x.AgentName).IsUnique();
        });

        modelBuilder.Entity<DataSourceState>(e =>
        {
            e.Property(x => x.SourceName).HasMaxLength(100);
            e.Property(x => x.Category).HasMaxLength(64);
            e.HasIndex(x => x.SourceName).IsUnique();
        });

        modelBuilder.Entity<DailySessionSummary>(e =>
        {
            e.Property(x => x.TradingDate).HasMaxLength(20);
            e.HasIndex(x => x.TradingDate).IsUnique();
        });

        modelBuilder.Entity<TradeLedgerEntry>(e =>
        {
            e.Property(x => x.TradeCode).HasMaxLength(64);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Sector).HasMaxLength(64);
            e.Property(x => x.Direction).HasMaxLength(16);
            e.HasIndex(x => x.Symbol);
            e.HasIndex(x => x.SellTimeUtc);
            e.HasIndex(x => x.Sector);
        });

        modelBuilder.Entity<BackgroundServiceHealth>(e =>
        {
            e.Property(x => x.ServiceName).HasMaxLength(100);
            e.Property(x => x.Status).HasMaxLength(32);
            e.HasIndex(x => x.ServiceName).IsUnique();
        });

        modelBuilder.Entity<MarketMemoryRecord>(e =>
        {
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.MoveCategory).HasMaxLength(80);
            e.Property(x => x.EventDate).HasMaxLength(20);
            e.Property(x => x.Sector).HasMaxLength(64);
            e.HasIndex(x => x.Symbol);
            e.HasIndex(x => x.MoveCategory);
            e.HasIndex(x => x.EventDate);
        });

        modelBuilder.Entity<DiscoveredPattern>(e =>
        {
            e.Property(x => x.PatternName).HasMaxLength(200);
            e.Property(x => x.SectorFilter).HasMaxLength(64);
            e.HasIndex(x => x.PatternName).IsUnique();
        });

        modelBuilder.Entity<DailyWinnerRecord>(e =>
        {
            e.Property(x => x.TradingDate).HasMaxLength(20);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.CompanyName).HasMaxLength(128);
            e.Property(x => x.Sector).HasMaxLength(64);
            e.HasIndex(x => new { x.TradingDate, x.Symbol }).IsUnique();
            e.HasIndex(x => x.TradingDate);
        });
    }
}
