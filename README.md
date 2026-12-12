# ATOS — AI Trading Operating System

Production-grade **AI Trading Operating System** for the Indian Stock Market (NSE), built with Clean Architecture, CQRS, real-time SignalR streaming, multi-agent quantitative AI, an isolated Trading MCP Server, Shoonya API execution, strict non-bypassable risk controls, and a transparent React + TradingView dashboard.

---

## Core Principles

1. **Capital Preservation First**: If a setup fails the weighted confidence threshold or any risk rule, the system returns **NO TRADE** instead of forcing a trade.
2. **Non-Bypassable Risk Management Engine**:
   - **Maximum Daily Loss**: Strictly capped at **1%** of capital. Trading halts immediately if reached.
   - **Daily Profit Target**: **3%–4%** of capital. Trading halts immediately once target is secured.
   - **Emergency Kill Switch**: Instant operator override halting all autonomous and manual order placement.
3. **100% UI Transparency**: Every market tick, MCP tool call, indicator calculation, news sentiment score, risk check, order payload, and post-trade learning record streams live to the **Live Event Console** and is persisted for **Time Travel Replay**.

---

## Architecture

- **Frontend (`frontend/`)**: React 18, TypeScript, Tailwind CSS, TradingView Lightweight Charts, SignalR client (`@microsoft/signalr`).
- **Backend (`backend/`)**: .NET Clean Architecture (`ATOS.Domain`, `ATOS.Application`, `ATOS.Infrastructure`, `ATOS.Api`) with MediatR CQRS, EF Core (PostgreSQL/TimescaleDB + SQLite local fallback), Redis caching, Serilog, OpenTelemetry, SignalR (`/hubs/events`).
- **AI Services (`ai-services/`)**: Python FastAPI microservice with 12-indicator quantitative math (`EMA 20/50/200`, `RSI`, `MACD`, `Bollinger Bands`, `VWAP`, `ATR`, `ADX`, `SuperTrend`, `Ichimoku`, `Pivot Points`), multi-agent pipeline, 11-factor Weighted Decision Engine, Backtesting Engine, and Grounded AI Assistant.
- **MCP Server (`mcp-server/`)**: Python FastMCP Trading Server exposing 23 Market, Historical, News, Pattern, Risk, and Execution tools with live audit logging to the Backend Event Console.

---

## Quick Start (Local Windows Dev)

### 1. Install Dependencies
```powershell
# Python AI Services & MCP Server
pip install -r ai-services/requirements.txt
pip install -r mcp-server/requirements.txt

# Frontend
cd frontend
npm.cmd install
cd ..
```

### 2. Run Tests
```powershell
# .NET Unit & Integration Tests
dotnet test backend

# Python AI Services Tests
python -m pytest ai-services/tests

# Python MCP Server Tests
python -m pytest mcp-server/tests

# Frontend Typecheck & Production Build
cd frontend; npm.cmd run build
```

### 3. Launch Full OS
```powershell
./scripts/start-dev.ps1
```
- **Dashboard UI**: `http://localhost:5173`
- **Backend Swagger**: `http://localhost:5000/swagger`
- **AI Services Docs**: `http://localhost:8001/docs`

### 4. Docker / Azure Deployment
```bash
cd deploy
cp .env.example .env
docker compose up --build
```
See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), [docs/API.md](docs/API.md), and [docs/SHOONYA_SETUP.md](docs/SHOONYA_SETUP.md) for full details.
