# ATOS System Architecture

## Microservice Topology

```
+-----------------------------+        SignalR / REST        +--------------------------------+
|  React + TypeScript OS UI   | <--------------------------> |  .NET Backend API (ATOS.Api)   |
|  - TradingView Charts       |                              |  - Clean Architecture + CQRS   |
|  - 11 Operational Views     |                              |  - Non-Bypassable Risk Engine  |
|  - Time Travel Replay       |                              |  - Shoonya Execution Gateway   |
+-----------------------------+                              +----+----------------------+----+
                                                                  |                      ^
                                                     REST /v1/*   |                      | /api/mcp/audit
                                                                  v                      |
+-----------------------------+                              +----+----------------------+----+
|  PostgreSQL / TimescaleDB   | <---- EF Core Persistence    |  Python FastAPI AI Services    |
|  Redis Cache                |                              |  - 10 Independent AI Agents    |
+-----------------------------+                              |  - Weighted Decision Engine    |
                                                             |  - Backtester & AI Assistant   |
                                                             +----+---------------------------+
                                                                  ^
                                                                  |
                                                             +----+---------------------------+
                                                             |  Trading MCP Server (FastMCP)  |
                                                             |  - 23 Audited Market/Risk/Exec |
                                                             +--------------------------------+
```

## Clean Architecture Layers (`backend/`)

1. **`ATOS.Domain`**: Zero-dependency domain core containing entities (`SystemEvent`, `MarketCandle`, `MarketQuoteSnapshot`, `TradeDecision`, `TradeOrder`, `Position`, `TradeLearningRecord`, `AgentState`, `DataSourceState`, `SystemSettings`, `DailySessionSummary`) and `RiskPolicyEvaluator` enforcing the 1% daily loss cap, 3–4% profit target lock, kill switch, and R:R sizing.
2. **`ATOS.Application`**: MediatR CQRS commands/queries (`RunSymbolAnalysisCommand`, `PlaceManualOrderCommand`, `ClosePositionCommand`, `GetDashboardQuery`, `GetTimeTravelSessionQuery`) and service abstractions.
3. **`ATOS.Infrastructure`**: EF Core `AtosDbContext` (PostgreSQL + SQLite fallback), `ShoonyaClient`, `MarketDataCollector` (Yahoo Finance + local NSE cache), `AiServiceClient`, `EventStreamPublisher` (SignalR), `RiskManagementEngine`, `TradingLoopHostedService`, and `DatabaseSeeder`.
4. **`ATOS.Api`**: ASP.NET Core controllers, Swagger/OpenAPI, Serilog structured logging, OpenTelemetry tracing, and SignalR `/hubs/events`.

## Weighted AI Decision Engine

| Factor | Weight |
|---|---|
| Technical Analysis | 15% |
| Price Action | 15% |
| Volume | 15% |
| Order Flow | 10% |
| Historical Pattern | 10% |
| News Sentiment | 10% |
| Market Trend | 10% |
| Sector Strength | 5% |
| Volatility | 5% |
| Risk/Reward | 5% |
| AI Confidence | 10% |

If `FinalScore < ConfidenceThreshold` or `RiskPolicyEvaluator` rejects, the system emits `NO TRADE`.
