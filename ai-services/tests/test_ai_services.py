from fastapi.testclient import TestClient
from app.main import app

client = TestClient(app)


def _sample_candles(count: int = 60, trend: float = 1.0):
    candles = []
    price = 1250.0
    for i in range(count):
        open_p = price
        close_p = round(price + trend * (1.2 if i % 3 != 0 else -0.4), 2)
        candles.append({
            "timestamp": f"2026-12-04T09:{15 + (i % 45):02d}:00Z",
            "open": open_p,
            "high": round(max(open_p, close_p) + 1.5, 2),
            "low": round(min(open_p, close_p) - 1.2, 2),
            "close": close_p,
            "volume": 50000 + (i * 1500),
            "delivery_percent": 52.0,
        })
        price = close_p
    return candles


def test_health_endpoint():
    res = client.get("/health")
    assert res.status_code == 200
    assert res.json()["status"] == "healthy"


def test_analyze_returns_all_indicators_and_decision():
    candles = _sample_candles(60, trend=1.5)
    last_close = candles[-1]["close"]
    res = client.post("/api/v1/analyze", json={
        "symbol": "RELIANCE",
        "quote": {
            "ltp": last_close,
            "previous_close": 1245.0,
            "volume": 4500000,
            "total_buy_qty": 320000,
            "total_sell_qty": 180000,
            "bid_ask_imbalance": 28.0,
        },
        "candles": candles,
        "news": [{"title": "Strong enterprise 5G expansion beat", "sentiment_score": 0.75}],
        "confidence_threshold": 70.0,
    })
    assert res.status_code == 200
    data = res.json()
    assert data["symbol"] == "RELIANCE"
    assert "ema200" in data["indicators"]
    assert "ichimoku" in data["indicators"]
    assert "pivots" in data["indicators"]
    assert len(data["decision_hierarchy"]) == 9
    assert len(data["trader_checklist"]) == 11
    assert "why_selected" in data["structured_rationale"]
    assert "invalidation_conditions" in data["structured_rationale"]
    assert data["decision"] in ("BUY", "NO TRADE")


def test_analyze_forces_no_trade_when_below_threshold():
    candles = _sample_candles(60, trend=0.0)
    res = client.post("/api/v1/analyze", json={
        "symbol": "HDFCBANK",
        "quote": {
            "ltp": 1250.0,
            "previous_close": 1250.0,
            "volume": 100000,
            "total_buy_qty": 100000,
            "total_sell_qty": 140000,
            "bid_ask_imbalance": -16.0,
        },
        "candles": candles,
        "news": [],
        "confidence_threshold": 90.0,
    })
    assert res.status_code == 200
    assert res.json()["decision"] == "NO TRADE"


def test_backtest_metrics():
    candles = _sample_candles(90, trend=1.2)
    res = client.post("/api/v1/backtest", json={
        "symbol": "RELIANCE",
        "strategy": "AdaptiveMultiFactor",
        "initial_capital": 1000000.0,
        "confidence_threshold": 72.0,
        "candles": candles,
    })
    assert res.status_code == 200
    data = res.json()
    for key in ("winRate", "maxDrawdownPercent", "netProfit", "sharpeRatio", "profitFactor", "maxLosingStreak"):
        assert key in data


def test_assistant_low_volume_query():
    res = client.post("/api/v1/assistant/query", json={
        "question": "Show all losing trades caused by low volume.",
        "context": {
            "learning": [
                {"symbol": "TATAMOTORS", "direction": "BUY", "outcome": "LOSS", "pnl": -510, "pnlPercent": -0.81, "lessonsLearned": "Losing trade caused by low volume (RVOL 0.82x)."}
            ]
        },
    })
    assert res.status_code == 200
    assert "TATAMOTORS" in res.json()["answer"]


def test_zero_volume_closing_bar_uses_latest_active_bar():
    candles = _sample_candles(60, trend=1.5)
    candles[-2]["volume"] = 250000
    candles[-1]["volume"] = 0
    last_close = candles[-1]["close"]
    res = client.post("/api/v1/analyze", json={
        "symbol": "AXISBANK",
        "quote": {
            "ltp": last_close,
            "previous_close": 1245.0,
            "volume": 8500000,
            "total_buy_qty": 0,
            "total_sell_qty": 0,
            "bid_ask_imbalance": 0.0,
        },
        "candles": candles,
        "news": [],
        "confidence_threshold": 72.0,
    })
    assert res.status_code == 200
    data = res.json()
    assert data["scores"]["volume"] > 50.0
    assert data["scores"]["historical"] >= 60.0
