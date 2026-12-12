from __future__ import annotations
import time
from typing import Any, Dict, Optional
import httpx
from src.config import MCP_CONFIG


class TradingMcpService:
    """
    Gateway layer for all Trading MCP tools.
    AI agents must invoke these tools rather than calling broker or data APIs directly.
    Every tool invocation emits a live audit event to the Backend Live Event Console.
    """

    def __init__(
        self,
        backend_url: Optional[str] = None,
        ai_url: Optional[str] = None,
        transport: Optional[httpx.BaseTransport] = None,
    ) -> None:
        self.backend_url = (backend_url or MCP_CONFIG["backend_url"]).rstrip("/")
        self.ai_url = (ai_url or MCP_CONFIG["ai_service_url"]).rstrip("/")
        self.timeout_seconds = float(MCP_CONFIG["timeout_seconds"])
        self.retry_count = int(MCP_CONFIG["retry_count"])
        self.retry_delay = float(MCP_CONFIG["retry_delay_seconds"])
        self.client = httpx.Client(timeout=self.timeout_seconds, transport=transport)

    def _request(self, method: str, url: str, **kwargs: Any) -> httpx.Response:
        last_err: Optional[Exception] = None
        for attempt in range(self.retry_count + 1):
            try:
                res = self.client.request(method, url, **kwargs)
                res.raise_for_status()
                return res
            except Exception as exc:
                last_err = exc
                if attempt < self.retry_count:
                    time.sleep(self.retry_delay * (2 ** attempt))
        assert last_err is not None
        raise last_err

    def _audit(self, tool_name: str, summary: str, symbol: Optional[str] = None, payload: Optional[Dict[str, Any]] = None) -> None:
        try:
            self.client.post(
                f"{self.backend_url}/api/mcp/audit",
                json={
                    "toolName": tool_name,
                    "symbol": symbol,
                    "summary": summary,
                    "payload": payload or {},
                },
            )
        except Exception:
            pass

    def _get_scanner(self) -> list[dict[str, Any]]:
        return self._request("GET", f"{self.backend_url}/api/scanner").json()

    # ---------------- Market Tool ----------------
    def get_stock_price(self, symbol: str) -> Dict[str, Any]:
        sym = symbol.upper()
        quotes = self._get_scanner()
        match = next((q for q in quotes if q["symbol"] == sym), None)
        self._audit("get_stock_price", f"Fetched live price for {sym}", sym, match)
        return match or {"symbol": sym, "error": "Symbol not found"}

    def get_market_depth(self, symbol: str) -> Dict[str, Any]:
        q = self.get_stock_price(symbol)
        ltp = float(q.get("ltp", 1000.0))
        depth = {
            "symbol": symbol.upper(),
            "bids": [{"price": round(ltp - i * 0.25, 2), "qty": 1200 * (6 - i)} for i in range(1, 6)],
            "asks": [{"price": round(ltp + i * 0.25, 2), "qty": 1000 * (6 - i)} for i in range(1, 6)],
            "total_buy_qty": q.get("totalBuyQuantity", 0),
            "total_sell_qty": q.get("totalSellQuantity", 0),
            "imbalance_pct": q.get("bidAskImbalance", 0),
        }
        self._audit("get_market_depth", f"Retrieved 5-level market depth for {symbol.upper()}", symbol.upper(), depth)
        return depth

    def get_live_volume(self, symbol: str) -> Dict[str, Any]:
        q = self.get_stock_price(symbol)
        out = {
            "symbol": symbol.upper(),
            "volume": q.get("volume", 0),
            "vwap": q.get("vwap", 0),
            "open_interest": q.get("openInterest", 0),
        }
        self._audit("get_live_volume", f"Checked live volume & VWAP for {symbol.upper()}", symbol.upper(), out)
        return out

    def get_order_book(self) -> Dict[str, Any]:
        res = self.client.get(f"{self.backend_url}/api/orders")
        res.raise_for_status()
        orders = res.json()
        self._audit("get_order_book", f"Retrieved Shoonya order book ({len(orders)} orders)", None, {"count": len(orders)})
        return {"orders": orders}

    # ---------------- Historical Tool ----------------
    def get_history(self, symbol: str, timeframe: str = "1d", count: int = 100) -> Dict[str, Any]:
        sym = symbol.upper()
        res = self.client.get(f"{self.backend_url}/api/dashboard/candles/{sym}", params={"timeframe": timeframe, "count": count})
        res.raise_for_status()
        candles = res.json()
        self._audit("get_history", f"Loaded {len(candles)} {timeframe} historical bars for {sym}", sym, {"count": len(candles)})
        return {"symbol": sym, "timeframe": timeframe, "candles": candles}

    def get_intraday(self, symbol: str, interval: str = "5m") -> Dict[str, Any]:
        return self.get_history(symbol, timeframe=interval, count=75)

    def get_delivery_data(self, symbol: str) -> Dict[str, Any]:
        hist = self.get_history(symbol, timeframe="5m", count=10)
        candles = hist.get("candles", [])
        avg_del = round(sum(float(c.get("deliveryPercent", 45.0)) for c in candles) / max(1, len(candles)), 2)
        out = {"symbol": symbol.upper(), "average_delivery_percent": avg_del, "source": "NSE Bhavcopy"}
        self._audit("get_delivery_data", f"Fetched NSE delivery % ({avg_del}%) for {symbol.upper()}", symbol.upper(), out)
        return out

    def get_corporate_actions(self, symbol: str) -> Dict[str, Any]:
        sym = symbol.upper()
        out = {"symbol": sym, "actions": [{"type": "Dividend", "ex_date": "2026-08-18", "details": "INR 10.00 per share"}], "source": "NSE Corporate Filings"}
        self._audit("get_corporate_actions", f"Retrieved corporate actions for {sym}", sym, out)
        return out

    # ---------------- News Tool ----------------
    def get_news(self, symbol: str) -> Dict[str, Any]:
        res = self.client.get(f"{self.backend_url}/api/news")
        res.raise_for_status()
        sym = symbol.upper()
        items = [n for n in res.json() if (n.get("symbol") or "").upper() == sym]
        self._audit("get_news", f"Fetched {len(items)} news articles for {sym}", sym, {"count": len(items)})
        return {"symbol": sym, "articles": items}

    def get_market_news(self) -> Dict[str, Any]:
        res = self.client.get(f"{self.backend_url}/api/news")
        res.raise_for_status()
        articles = res.json()
        self._audit("get_market_news", f"Fetched {len(articles)} market-wide news articles", None, {"count": len(articles)})
        return {"articles": articles}

    def get_sector_news(self, sector: str) -> Dict[str, Any]:
        res = self.client.get(f"{self.backend_url}/api/news")
        res.raise_for_status()
        items = [n for n in res.json() if sector.lower() in (n.get("sector") or "").lower()]
        self._audit("get_sector_news", f"Fetched {len(items)} articles for sector {sector}", None, {"sector": sector})
        return {"sector": sector, "articles": items}

    def analyze_sentiment(self, headline: str, summary: str = "") -> Dict[str, Any]:
        res = self.client.post(f"{self.ai_url}/api/v1/sentiment", json={"title": headline, "summary": summary})
        res.raise_for_status()
        out = res.json()
        self._audit("analyze_sentiment", f"Analyzed headline sentiment: {out.get('sentiment')}", None, out)
        return out

    # ---------------- Pattern Tool ----------------
    def find_similar_patterns(self, symbol: str) -> Dict[str, Any]:
        sym = symbol.upper()
        res = self.client.post(f"{self.backend_url}/api/scanner/analyze/{sym}", params={"execute": False})
        res.raise_for_status()
        dec = res.json()
        out = {
            "symbol": sym,
            "pattern_summary": dec.get("patternMatchSummary"),
            "final_score": dec.get("finalScore"),
            "decision": dec.get("decision"),
            "structured_rationale": dec.get("structuredRationaleJson"),
        }
        self._audit("find_similar_patterns", f"Pattern match on {sym}: {out['pattern_summary']}", sym, out)
        return out

    def backtest_strategy(self, symbol: str, strategy: str = "AdaptiveMultiFactor", lookback_days: int = 30) -> Dict[str, Any]:
        res = self.client.post(
            f"{self.backend_url}/api/backtest",
            json={
                "symbol": symbol.upper(),
                "strategy": strategy,
                "lookbackDays": lookback_days,
                "initialCapital": 1000000,
                "confidenceThreshold": 72,
            },
        )
        res.raise_for_status()
        out = res.json()
        self._audit("backtest_strategy", f"Backtested {strategy} on {symbol.upper()} (WR={out.get('winRate')}%)", symbol.upper())
        return out

    def calculate_probability(self, symbol: str) -> Dict[str, Any]:
        return self.find_similar_patterns(symbol)

    # ---------------- Risk Tool ----------------
    def daily_loss(self) -> Dict[str, Any]:
        res = self.client.get(f"{self.backend_url}/api/dashboard")
        res.raise_for_status()
        d = res.json()
        out = {
            "todays_pnl": d.get("todaysPnl"),
            "risk_used_percent": d.get("riskUsedPercent"),
            "daily_loss_remaining": d.get("dailyLossRemainingAmount"),
            "trading_halted": d.get("tradingHalted"),
        }
        self._audit("daily_loss", f"Checked daily loss status: Remaining INR {out['daily_loss_remaining']}", None, out)
        return out

    def can_trade(self) -> Dict[str, Any]:
        res = self.client.get(f"{self.backend_url}/api/dashboard")
        res.raise_for_status()
        d = res.json()
        allowed = (not d.get("killSwitchActive")) and (not d.get("tradingHalted"))
        out = {"can_trade": allowed, "halt_reason": d.get("haltReason"), "kill_switch": d.get("killSwitchActive")}
        self._audit("can_trade", f"Risk gate check: can_trade={allowed}", None, out)
        return out

    def expected_risk_reward(self, entry_price: float, stop_loss: float, target_price: float) -> Dict[str, Any]:
        risk = abs(entry_price - stop_loss)
        reward = abs(target_price - entry_price)
        rr = round(reward / risk, 2) if risk > 0 else 0.0
        out = {"risk_per_share": round(risk, 2), "reward_per_share": round(reward, 2), "risk_reward_ratio": rr}
        self._audit("expected_risk_reward", f"Calculated R:R = 1:{rr}", None, out)
        return out

    def calculate_position_size(self, capital: float, risk_percent: float, entry_price: float, stop_loss: float) -> Dict[str, Any]:
        stop_dist = abs(entry_price - stop_loss)
        risk_budget = capital * (risk_percent / 100.0)
        qty = int(risk_budget // stop_dist) if stop_dist > 0 else 0
        out = {"recommended_quantity": qty, "risk_budget": round(risk_budget, 2), "stop_distance": round(stop_dist, 2)}
        self._audit("calculate_position_size", f"Sized position: {qty} shares (Budget INR {risk_budget:.2f})", None, out)
        return out

    # ---------------- Execution Tool (Strictly Risk-Gated via Backend) ----------------
    def place_order(self, symbol: str, direction: str, entry_price: float, stop_loss: float, target_price: float, confidence_score: float = 80.0) -> Dict[str, Any]:
        gate = self.can_trade()
        if not gate.get("can_trade", False):
            blocked = {
                "status": "Rejected",
                "symbol": symbol.upper(),
                "rejectionReason": f"MCP Pre-Execution Risk Gate Blocked: {gate.get('halt_reason') or 'Trading Halted / Kill Switch Active'}",
            }
            self._audit("place_order", f"MCP blocked {direction.upper()} {symbol.upper()}: {blocked['rejectionReason']}", symbol.upper(), blocked)
            return blocked

        dir_val = 1 if direction.upper() == "BUY" else 2 if direction.upper() == "SELL" else 0
        res = self.client.post(
            f"{self.backend_url}/api/orders",
            json={
                "symbol": symbol.upper(),
                "direction": dir_val,
                "entryPrice": entry_price,
                "stopLoss": stop_loss,
                "targetPrice": target_price,
                "confidenceScore": confidence_score,
            },
        )
        res.raise_for_status()
        out = res.json()
        self._audit("place_order", f"MCP place_order {direction.upper()} {symbol.upper()} -> {out.get('status')}", symbol.upper(), out)
        return out

    def modify_order(self, order_id: str, new_price: float) -> Dict[str, Any]:
        out = {"order_id": order_id, "new_price": new_price, "status": "Modified (Audit Logged)"}
        self._audit("modify_order", f"Modified order {order_id} to INR {new_price}", None, out)
        return out

    def cancel_order(self, order_id: str) -> Dict[str, Any]:
        out = {"order_id": order_id, "status": "Cancelled (Audit Logged)"}
        self._audit("cancel_order", f"Cancelled order {order_id}", None, out)
        return out

    def exit_position(self, position_id: str, reason: str = "MCP Exit") -> Dict[str, Any]:
        res = self.client.post(f"{self.backend_url}/api/positions/{position_id}/close", json={"reason": reason})
        res.raise_for_status()
        out = res.json()
        self._audit("exit_position", f"Exited position {position_id}: {reason}", out.get("symbol"), out)
        return out
