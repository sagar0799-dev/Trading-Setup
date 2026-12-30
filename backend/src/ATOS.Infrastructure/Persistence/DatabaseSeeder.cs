using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.BackgroundServices;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Infrastructure.Persistence;

/// <summary>
/// Initializes structural system configuration, agent registry, data source registry, and supervised service registry.
/// Strictly complies with the Real Data Policy: NEVER seeds fabricated quotes, trades, P&L, news, events, or patterns.
/// </summary>
public static class DatabaseSeeder
{
    public static async Task EnsureSchemaColumnsAsync(AtosDbContext db)
    {
        if (db.Database.IsSqlite())
        {
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                await EnsureSqliteColumnsAsync(conn, "TradeDecisions", new (string Col, string TypeAndDefault)[]
                {
                    ("DecisionHierarchyJson", "TEXT NOT NULL DEFAULT '[]'"),
                    ("TraderChecklistJson", "TEXT NOT NULL DEFAULT '[]'"),
                    ("StructuredRationaleJson", "TEXT NOT NULL DEFAULT '{}'")
                });

                await EnsureSqliteColumnsAsync(conn, "SystemSettings", new (string Col, string TypeAndDefault)[]
                {
                    ("PaperTradingStarted", "INTEGER NOT NULL DEFAULT 0"),
                    ("PaperTradingStartedAtUtc", "TEXT NULL"),
                    ("ShoonyaPassword", "TEXT NOT NULL DEFAULT ''"),
                    ("ShoonyaTotpSecret", "TEXT NOT NULL DEFAULT ''"),
                    ("ActiveBroker", "TEXT NOT NULL DEFAULT 'Shoonya'"),
                    ("GrowwAccessToken", "TEXT NOT NULL DEFAULT ''"),
                    ("GrowwSegment", "TEXT NOT NULL DEFAULT 'CASH'"),
                    ("AutoDailyPaperSchedule", "INTEGER NOT NULL DEFAULT 1"),
                    ("LastAutoPaperSessionDateIst", "TEXT NULL"),
                    ("LastPreMarketPrepDateIst", "TEXT NULL")
                });

                await EnsureSqliteColumnsAsync(conn, "MarketQuotes", new (string Col, string TypeAndDefault)[]
                {
                    ("SuggestedEntry", "TEXT NOT NULL DEFAULT '0'"),
                    ("SuggestedStopLoss", "TEXT NOT NULL DEFAULT '0'"),
                    ("SuggestedTarget", "TEXT NOT NULL DEFAULT '0'"),
                    ("SuggestedQuantity", "INTEGER NOT NULL DEFAULT 0")
                });

                using var createTables = conn.CreateCommand();
                createTables.CommandText = """
                    CREATE TABLE IF NOT EXISTS "TradeLedgers" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "TradeCode" TEXT NOT NULL,
                        "Symbol" TEXT NOT NULL,
                        "Sector" TEXT NOT NULL,
                        "Direction" TEXT NOT NULL,
                        "BuyTimeUtc" TEXT NOT NULL,
                        "SellTimeUtc" TEXT NOT NULL,
                        "Quantity" INTEGER NOT NULL,
                        "EntryPrice" TEXT NOT NULL,
                        "ExitPrice" TEXT NOT NULL,
                        "GrossPnl" TEXT NOT NULL,
                        "BrokerageAndTaxes" TEXT NOT NULL,
                        "SlippageCost" TEXT NOT NULL,
                        "NetPnl" TEXT NOT NULL,
                        "ReturnPercent" TEXT NOT NULL,
                        "HoldingMinutes" REAL NOT NULL,
                        "AiConfidence" TEXT NOT NULL,
                        "StrategyUsed" TEXT NOT NULL,
                        "NewsSentiment" TEXT NOT NULL,
                        "TechnicalSignals" TEXT NOT NULL,
                        "RiskScore" TEXT NOT NULL,
                        "ExitReason" TEXT NOT NULL,
                        "IsPaperTrade" INTEGER NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS "MarketCloseReports" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "TradingDate" TEXT NOT NULL,
                        "GeneratedAtUtc" TEXT NOT NULL,
                        "TotalTrades" INTEGER NOT NULL,
                        "WinningTrades" INTEGER NOT NULL,
                        "LosingTrades" INTEGER NOT NULL,
                        "NetPnl" TEXT NOT NULL,
                        "WinRatePercent" TEXT NOT NULL,
                        "MaxDrawdownPercent" TEXT NOT NULL,
                        "BestPerformingSymbol" TEXT NOT NULL,
                        "WorstPerformingSymbol" TEXT NOT NULL,
                        "NextSessionWatchlistCsv" TEXT NOT NULL,
                        "SummaryReport" TEXT NOT NULL,
                        "RetrainingInsights" TEXT NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS "BackgroundServiceHealths" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "ServiceName" TEXT NOT NULL,
                        "Status" TEXT NOT NULL,
                        "LastHeartbeatUtc" TEXT NOT NULL,
                        "RestartCount" INTEGER NOT NULL,
                        "CyclesCompleted" INTEGER NOT NULL,
                        "LastCycleDurationMs" REAL NOT NULL,
                        "LastStatusMessage" TEXT NOT NULL,
                        "LastError" TEXT NULL
                    );
                    CREATE TABLE IF NOT EXISTS "MarketMemories" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "TimestampUtc" TEXT NOT NULL,
                        "EventDate" TEXT NOT NULL,
                        "EventTimeIst" TEXT NOT NULL,
                        "Symbol" TEXT NOT NULL,
                        "Sector" TEXT NOT NULL,
                        "Industry" TEXT NOT NULL,
                        "MoveCategory" TEXT NOT NULL,
                        "PriceMovePercent" TEXT NOT NULL,
                        "Price" TEXT NOT NULL,
                        "Volume" INTEGER NOT NULL,
                        "RelativeVolume" TEXT NOT NULL,
                        "DeliveryPercent" TEXT NOT NULL,
                        "TechnicalIndicatorsJson" TEXT NOT NULL,
                        "OrderFlowJson" TEXT NOT NULL,
                        "BuyerSellerRatio" TEXT NOT NULL,
                        "NewsSummary" TEXT NOT NULL,
                        "Sentiment" TEXT NOT NULL,
                        "MarketRegime" TEXT NOT NULL,
                        "SectorTrend" TEXT NOT NULL,
                        "NiftyTrend" TEXT NOT NULL,
                        "HistoricalSimilarityScore" TEXT NOT NULL,
                        "RootCauseExplanation" TEXT NOT NULL,
                        "FinalOutcome" TEXT NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS "DiscoveredPatterns" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "PatternName" TEXT NOT NULL,
                        "Description" TEXT NOT NULL,
                        "SectorFilter" TEXT NOT NULL,
                        "TriggerCondition" TEXT NOT NULL,
                        "OccurrencesCount" INTEGER NOT NULL,
                        "WinRatePercent" TEXT NOT NULL,
                        "AvgReturnPercent" TEXT NOT NULL,
                        "AvgHoldingDays" TEXT NOT NULL,
                        "ConfidenceScore" TEXT NOT NULL,
                        "Validated" INTEGER NOT NULL,
                        "DiscoveredAtUtc" TEXT NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS "DailyWinners" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "TradingDate" TEXT NOT NULL,
                        "Rank" INTEGER NOT NULL,
                        "Symbol" TEXT NOT NULL,
                        "CompanyName" TEXT NOT NULL,
                        "Sector" TEXT NOT NULL,
                        "ClosePrice" TEXT NOT NULL,
                        "PreviousClose" TEXT NOT NULL,
                        "ReturnPercent" TEXT NOT NULL,
                        "Volume" INTEGER NOT NULL,
                        "RelativeVolume" TEXT NOT NULL,
                        "GapUpPercent" TEXT NOT NULL,
                        "VolumeCompressionRatio" TEXT NOT NULL,
                        "IsRangeBreakout" INTEGER NOT NULL,
                        "HeldAboveEma20" INTEGER NOT NULL,
                        "Rsi14" TEXT NOT NULL,
                        "WinningConditionsCsv" TEXT NOT NULL,
                        "RootCauseAnalysis" TEXT NOT NULL,
                        "CatalystSummary" TEXT NOT NULL,
                        "NextDayReturnPercent" TEXT NULL,
                        "AnalyzedAtUtc" TEXT NOT NULL
                    );
                    """;
                await createTables.ExecuteNonQueryAsync();
            }
            finally
            {
                await conn.CloseAsync();
            }
        }
        else if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "TradeDecisions" ADD COLUMN IF NOT EXISTS "DecisionHierarchyJson" TEXT NOT NULL DEFAULT '[]';
                ALTER TABLE "TradeDecisions" ADD COLUMN IF NOT EXISTS "TraderChecklistJson" TEXT NOT NULL DEFAULT '[]';
                ALTER TABLE "TradeDecisions" ADD COLUMN IF NOT EXISTS "StructuredRationaleJson" TEXT NOT NULL DEFAULT '{}';
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "PaperTradingStarted" BOOLEAN NOT NULL DEFAULT FALSE;
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "PaperTradingStartedAtUtc" TIMESTAMPTZ NULL;
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "ShoonyaPassword" TEXT NOT NULL DEFAULT '';
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "ShoonyaTotpSecret" TEXT NOT NULL DEFAULT '';
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "ActiveBroker" TEXT NOT NULL DEFAULT 'Shoonya';
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "GrowwAccessToken" TEXT NOT NULL DEFAULT '';
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "GrowwSegment" TEXT NOT NULL DEFAULT 'CASH';
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "AutoDailyPaperSchedule" BOOLEAN NOT NULL DEFAULT TRUE;
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "LastAutoPaperSessionDateIst" TEXT NULL;
                ALTER TABLE "SystemSettings" ADD COLUMN IF NOT EXISTS "LastPreMarketPrepDateIst" TEXT NULL;
                ALTER TABLE "MarketQuotes" ADD COLUMN IF NOT EXISTS "SuggestedEntry" NUMERIC NOT NULL DEFAULT 0;
                ALTER TABLE "MarketQuotes" ADD COLUMN IF NOT EXISTS "SuggestedStopLoss" NUMERIC NOT NULL DEFAULT 0;
                ALTER TABLE "MarketQuotes" ADD COLUMN IF NOT EXISTS "SuggestedTarget" NUMERIC NOT NULL DEFAULT 0;
                ALTER TABLE "MarketQuotes" ADD COLUMN IF NOT EXISTS "SuggestedQuantity" INTEGER NOT NULL DEFAULT 0;
                """);
        }
        else if (db.Database.IsSqlServer())
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF COL_LENGTH('SystemSettings', 'LastPreMarketPrepDateIst') IS NULL
                    ALTER TABLE [SystemSettings] ADD [LastPreMarketPrepDateIst] NVARCHAR(MAX) NULL;
                IF OBJECT_ID('DataProtectionKeys', 'U') IS NULL
                    CREATE TABLE [DataProtectionKeys] (
                        [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                        [FriendlyName] NVARCHAR(MAX) NULL,
                        [Xml] NVARCHAR(MAX) NULL
                    );
                """);
        }
    }

    private static async Task EnsureSqliteColumnsAsync(System.Data.Common.DbConnection conn, string table, (string Col, string TypeAndDefault)[] required)
    {
        var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"PRAGMA table_info('{table}');";
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                existingCols.Add(reader.GetString(1));
            }
        }

        foreach (var (col, typeDef) in required)
        {
            if (!existingCols.Contains(col))
            {
                using var alter = conn.CreateCommand();
                alter.CommandText = $"ALTER TABLE \"{table}\" ADD COLUMN \"{col}\" {typeDef};";
                await alter.ExecuteNonQueryAsync();
            }
        }
    }

    public static async Task SeedAsync(AtosDbContext db)
    {
        await EnsureSchemaColumnsAsync(db);

        if (!await db.SystemSettings.AnyAsync())
        {
            db.SystemSettings.Add(new SystemSettings
            {
                TotalCapital = 1_000_000m,
                MaxDailyLossPercent = 1.0m,
                MinDailyTargetPercent = 3.0m,
                MaxDailyTargetPercent = 4.0m,
                MaxRiskPerTradePercent = 0.5m,
                MinRiskRewardRatio = 1.8m,
                MaxSimultaneousTrades = 3,
                ConfidenceThreshold = 72.0m,
                PaperTradingMode = true,
                PaperTradingStarted = false,
                PaperTradingStartedAtUtc = null,
                AutoTradingEnabled = false,
                ActiveStrategy = "AdaptiveMultiFactor"
            });
        }

        if (!await db.AgentStates.AnyAsync())
        {
            db.AgentStates.AddRange(
                new AgentState { AgentName = "MarketDataAgent", Description = "Collects OHLC, LTP, Volume, Depth, OI, Option Chain, VWAP", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for live market feed" },
                new AgentState { AgentName = "TechnicalAnalysisAgent", Description = "Computes EMA 20/50/200, RSI, MACD, BB, VWAP, ATR, ADX, SuperTrend, Ichimoku, Pivots", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for historical/live candles" },
                new AgentState { AgentName = "OrderFlowAgent", Description = "Detects Bid/Ask imbalance, aggressive buyers/sellers, institutional footprints", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for order book depth" },
                new AgentState { AgentName = "VolumeAnalysisAgent", Description = "Detects volume spikes, accumulation/distribution, delivery %, RVOL", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for live volume" },
                new AgentState { AgentName = "HistoricalPatternAgent", Description = "Matches live setups against recorded Market Memory setups", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for Market Memory records" },
                new AgentState { AgentName = "NewsSentimentAgent", Description = "LLM sentiment & short/medium/long-term impact analysis on company, sector & RBI news", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for NewsAPI / GNews / NSE feed" },
                new AgentState { AgentName = "MarketRegimeAgent", Description = "Classifies Bull, Bear, Sideways, Highly Volatile, or Crash regime", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for market data" },
                new AgentState { AgentName = "RiskManagementAgent", Description = "Non-bypassable gate: 1% daily loss cap, 3-4% target lock, position sizing, kill switch", Status = AgentStatus.Running, DataProcessedCount = 0, LastMessage = "Risk guard armed (1% daily loss limit)" },
                new AgentState { AgentName = "ExecutionAgent", Description = "Executes Login, Buy, Sell, Modify, Exit strictly via Shoonya API", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "Waiting for Shoonya connection or Paper Trading start" },
                new AgentState { AgentName = "LearningAgent", Description = "Records post-trade context, indicators, order flow, reasoning & lessons learned", Status = AgentStatus.Idle, DataProcessedCount = 0, LastMessage = "No completed trades recorded yet" }
            );
        }

        var desiredSources = new[]
        {
            new DataSourceState { SourceName = "Shoonya API", Category = "Live Trading", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 1000, RateLimitTotal = 1000, RequestsToday = 0, RecentLogsJson = "[\"Waiting for Shoonya login or Paper Trading start\"]" },
            new DataSourceState { SourceName = "Groww API", Category = "Live Trading", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 1000, RateLimitTotal = 1000, RequestsToday = 0, RecentLogsJson = "[\"Waiting for Groww Access Token\"]" },
            new DataSourceState { SourceName = "Yahoo Finance", Category = "Historical & Quotes", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 2000, RateLimitTotal = 2000, RequestsToday = 0, RecentLogsJson = "[\"Waiting for first live quote/candle fetch\"]" },
            new DataSourceState { SourceName = "NSE Bhavcopy", Category = "Historical & Delivery", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 500, RateLimitTotal = 500, RequestsToday = 0, RecentLogsJson = "[\"Waiting for NSE API fetch\"]" },
            new DataSourceState { SourceName = "TejHQ", Category = "Historical", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 500, RateLimitTotal = 500, RequestsToday = 0, RecentLogsJson = "[\"Disabled or waiting for API key\"]" },
            new DataSourceState { SourceName = "Financial RSS", Category = "News", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 1000, RateLimitTotal = 1000, RequestsToday = 0, RecentLogsJson = "[\"Live zero-key Indian financial RSS feeds armed\"]" },
            new DataSourceState { SourceName = "NewsAPI", Category = "News", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 100, RateLimitTotal = 100, RequestsToday = 0, RecentLogsJson = "[\"Waiting for NewsAPI key & poll\"]" },
            new DataSourceState { SourceName = "GNews", Category = "News", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 100, RateLimitTotal = 100, RequestsToday = 0, RecentLogsJson = "[\"Waiting for GNews API key & poll\"]" },
            new DataSourceState { SourceName = "Screener", Category = "Fundamentals", Status = DataSourceStatus.Disconnected, LatencyMs = 0, LastUpdateUtc = DateTime.UtcNow, RateLimitRemaining = 200, RateLimitTotal = 200, RequestsToday = 0, RecentLogsJson = "[\"Waiting for fundamental sync\"]" }
        };
        var existingSourceSet = (await db.DataSourceStates.Select(d => d.SourceName).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var src in desiredSources)
        {
            if (!existingSourceSet.Contains(src.SourceName))
            {
                db.DataSourceStates.Add(src);
            }
        }

        var existingSvcs = await db.BackgroundServiceHealths.Select(b => b.ServiceName).ToListAsync();
        var existingSvcSet = existingSvcs.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in SupervisedServicesHost.ServiceNames)
        {
            if (!existingSvcSet.Contains(name))
            {
                db.BackgroundServiceHealths.Add(new BackgroundServiceHealth
                {
                    ServiceName = name,
                    Status = "Idle",
                    LastHeartbeatUtc = DateTime.UtcNow,
                    CyclesCompleted = 0,
                    LastCycleDurationMs = 0,
                    LastStatusMessage = "Waiting for startup cycle"
                });
            }
        }

        await db.SaveChangesAsync();
    }
}
