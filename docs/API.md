# ATOS REST, SignalR & MCP API Reference

## Backend REST Endpoints (`http://localhost:5000`)

| Method | Endpoint | Description |
|---|---|---|
| `GET` | `/health` | Service health check |
| `GET` | `/api/dashboard` | Capital, P&L, Risk used, Daily Target progress, Open positions, Agents, DataSources |
| `POST` | `/api/dashboard/kill-switch` | Toggle emergency kill switch (`{ "activate": true, "reason": "..." }`) |
| `GET` | `/api/dashboard/candles/{symbol}` | Historical/intraday OHLCV bars from local proprietary DB |
| `GET` | `/api/scanner` | Tracked NSE symbols with latest AI score & decision |
| `POST` | `/api/scanner/analyze/{symbol}?execute=false` | Run full multi-agent pipeline + risk check |
| `GET` | `/api/decisions` | Audit log of trade decisions & factor score breakdowns |
| `GET` | `/api/orders?status=` | Orders filtered by Pending/Filled/Cancelled/Rejected with Shoonya JSON payloads |
| `POST` | `/api/orders` | Submit risk-gated order through Shoonya gateway |
| `POST` | `/api/positions/{id}/close` | Exit open position & record TradeLearningRecord |
| `GET` | `/api/agents` | All 10 AI agent states |
| `POST` | `/api/agents/{name}/trigger` | Manually trigger an AI agent cycle |
| `GET` | `/api/data-sources` | Latency, rate limits, status, logs of all data providers |
| `POST` | `/api/data-sources/refresh` | Force refresh live market feeds |
| `GET` | `/api/events?limit=150&category=&symbol=` | Query event stream log |
| `GET` | `/api/time-travel?date=yyyy-MM-dd` | Full chronological session replay events |
| `GET` | `/api/learning?search=` | Search post-trade learning records |
| `POST` | `/api/backtest` | Run historical strategy backtest |
| `POST` | `/api/assistant/ask` | Query AI Assistant grounded in live DB context |
| `GET` / `PUT` | `/api/settings` | Read or update risk, strategy, LLM, and broker settings |

## SignalR Hub (`/hubs/events`)

Events broadcast in real time:
- `SystemEvent`
- `MarketQuote`
- `AgentState`
- `TradeDecision`
- `TradeOrder`

## AI Services Endpoints (`http://localhost:8001`)

- `POST /api/v1/analyze` — Multi-agent evaluation & 11-factor weighted scoring
- `POST /api/v1/backtest` — Strategy backtesting & performance metrics
- `POST /api/v1/assistant/query` — Grounded NL trade forensics
- `POST /api/v1/sentiment` — Headline sentiment & impact horizon classification

## Trading MCP Server Tools (`mcp-server/src/server.py`)

- **Market**: `get_stock_price`, `get_market_depth`, `get_live_volume`, `get_order_book`
- **Historical**: `get_history`, `get_intraday`, `get_delivery_data`, `get_corporate_actions`
- **News**: `get_news`, `get_market_news`, `get_sector_news`, `analyze_sentiment`
- **Pattern**: `find_similar_patterns`, `backtest_strategy`, `calculate_probability`
- **Risk**: `calculate_position_size`, `can_trade`, `daily_loss`, `expected_risk_reward`
- **Execution**: `place_order`, `modify_order`, `cancel_order`, `exit_position`
