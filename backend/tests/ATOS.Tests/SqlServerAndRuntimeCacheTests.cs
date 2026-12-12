using ATOS.Domain.Enums;
using ATOS.Infrastructure.Persistence;
using ATOS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ATOS.Tests;

public class SqlServerAndRuntimeCacheTests
{
    [Fact]
    public void AtosDbContext_SqlServerModel_HasBoundedMaxLengthOnAllIndexedStringColumns()
    {
        var opts = new DbContextOptionsBuilder<AtosDbContext>()
            .UseSqlServer("Server=tcp:localhost,1433;Initial Catalog=atos_trading;Encrypt=True;")
            .Options;

        using var db = new AtosDbContext(opts);
        var model = db.Model;

        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var index in entityType.GetIndexes())
            {
                foreach (var prop in index.Properties)
                {
                    if (prop.ClrType == typeof(string))
                    {
                        var maxLen = prop.GetMaxLength();
                        Assert.True(maxLen.HasValue && maxLen.Value > 0 && maxLen.Value <= 450,
                            $"Entity '{entityType.ClrType.Name}' indexed string property '{prop.Name}' must specify MaxLength <= 450 for SQL Server index compatibility.");
                    }
                }
            }
        }
    }

    [Fact]
    public void InMemoryLiveRuntimeCache_TracksHealthTelemetryAndNewsWithoutDbWrites()
    {
        var cache = new InMemoryLiveRuntimeCache();
        cache.UpsertServiceHealth("Market Data Service", "Running", 12.4, 0, null);
        cache.UpsertServiceHealth("Market Data Service", "Running", 8.2, 0, null);

        var healths = cache.GetServiceHealths();
        Assert.Single(healths);
        Assert.Equal(2, healths[0].CyclesCompleted);
        Assert.Equal(8.2, healths[0].LastCycleDurationMs);

        cache.UpsertDataSourceTelemetry("Yahoo Finance", DataSourceStatus.Connected, 45.3, null, "OK");
        var ds = new ATOS.Domain.Entities.DataSourceState { SourceName = "Yahoo Finance" };
        cache.ApplyDataSourceTelemetry(new[] { ds });
        Assert.Equal(DataSourceStatus.Connected, ds.Status);
        Assert.Equal(1, ds.RequestsToday);

        cache.TrackNewsTitles(new[] { "RBI holds repo rate steady" });
        Assert.True(cache.IsNewsTitleSeen("RBI holds repo rate steady"));
        Assert.False(cache.IsNewsTitleSeen("TCS wins major deal"));
    }
}
