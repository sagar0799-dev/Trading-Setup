import json
import httpx
from src.tools.trading_tools import TradingMcpService
from src.server import mcp


def _mock_transport(request: httpx.Request) -> httpx.Response:
    path = request.url.path
    if path == "/api/scanner":
        return httpx.Response(200, json=[{
            "symbol": "RELIANCE",
            "ltp": 1295.0,
            "volume": 4500000,
            "vwap": 1288.0,
            "totalBuyQuantity": 300000,
            "totalSellQuantity": 180000,
            "bidAskImbalance": 25.0,
            "openInterest": 1100000,
        }])
    if path == "/api/dashboard":
        return httpx.Response(200, json={
            "todaysPnl": -2000.0,
            "riskUsedPercent": 0.2,
            "dailyLossRemainingAmount": 8000.0,
            "tradingHalted": False,
            "killSwitchActive": False,
            "haltReason": None,
        })
    if path == "/api/orders" and request.method == "POST":
        return httpx.Response(200, json={"status": "Filled", "brokerOrderId": "SHN123"})
    if path == "/api/mcp/audit":
        return httpx.Response(200, json={"ok": True})
    return httpx.Response(200, json=[])


def test_mcp_tools_registered():
    tool_names = set(mcp._tool_manager._tools.keys())
    expected = {
        "get_stock_price", "get_market_depth", "get_live_volume", "get_order_book",
        "get_history", "get_intraday", "get_delivery_data", "get_corporate_actions",
        "get_news", "get_market_news", "get_sector_news", "analyze_sentiment",
        "find_similar_patterns", "backtest_strategy", "calculate_probability",
        "calculate_position_size", "can_trade", "daily_loss", "expected_risk_reward",
        "place_order", "modify_order", "cancel_order", "exit_position",
    }
    assert expected.issubset(tool_names)


def test_mcp_service_market_risk_and_execution():
    svc = TradingMcpService(transport=httpx.MockTransport(_mock_transport))
    price = svc.get_stock_price("RELIANCE")
    assert price["ltp"] == 1295.0

    depth = svc.get_market_depth("RELIANCE")
    assert len(depth["bids"]) == 5

    sizing = svc.calculate_position_size(1_000_000, 0.5, 1300, 1290)
    assert sizing["recommended_quantity"] == 500

    rr = svc.expected_risk_reward(1300, 1290, 1325)
    assert rr["risk_reward_ratio"] == 2.5

    gate = svc.can_trade()
    assert gate["can_trade"] is True

    order = svc.place_order("RELIANCE", "BUY", 1295.0, 1285.0, 1320.0, 85.0)
    assert order["status"] == "Filled"


def test_mcp_place_order_blocked_when_kill_switch_active():
    def halted_transport(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/api/dashboard":
            return httpx.Response(200, json={"killSwitchActive": True, "tradingHalted": True, "haltReason": "1% Daily Loss Hit"})
        return httpx.Response(200, json={"ok": True})

    svc = TradingMcpService(transport=httpx.MockTransport(halted_transport))
    res = svc.place_order("RELIANCE", "BUY", 1295.0, 1285.0, 1320.0, 90.0)
    assert res["status"] == "Rejected"
    assert "Risk Gate Blocked" in res["rejectionReason"]
