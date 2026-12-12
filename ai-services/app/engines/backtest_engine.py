from __future__ import annotations
from typing import Dict, Any, List
import numpy as np
from app.core.indicators import compute_all_indicators


def run_backtest(payload: Dict[str, Any]) -> Dict[str, Any]:
    symbol = payload["symbol"]
    strategy = payload.get("strategy", "AdaptiveMultiFactor")
    initial_capital = float(payload.get("initial_capital", 1_000_000.0))
    candles: List[Dict[str, Any]] = payload.get("candles", [])

    equity = initial_capital
    peak = initial_capital
    max_dd = 0.0
    wins = 0
    losses = 0
    current_streak = 0
    max_losing_streak = 0
    gross_profit = 0.0
    gross_loss = 0.0
    returns: List[float] = []
    equity_curve = []
    trades = []

    if len(candles) < 30:
        return {
            "symbol": symbol,
            "strategy": strategy,
            "totalTrades": 0,
            "winRate": 0.0,
            "maxDrawdownPercent": 0.0,
            "netProfit": 0.0,
            "sharpeRatio": 0.0,
            "profitFactor": 0.0,
            "maxLosingStreak": 0,
            "equityCurve": [],
            "trades": [],
        }

    i = 25
    while i < len(candles) - 3:
        window = candles[: i + 1]
        ind = compute_all_indicators(window)
        curr_close = float(candles[i]["close"])
        prev_vol = float(candles[i - 1]["volume"])
        curr_vol = float(candles[i]["volume"])

        signal = None
        if curr_close > ind["ema20"] and curr_vol > prev_vol * 1.1 and 45 <= ind["rsi"] <= 72:
            signal = "BUY"
        elif strategy != "LongOnlyMomentum" and curr_close < ind["ema20"] and ind["macd_hist"] < 0 and curr_vol > prev_vol:
            signal = "SELL"

        if signal:
            exit_bar = candles[i + 3]
            exit_price = float(exit_bar["close"])
            risk_budget = equity * 0.005
            stop_dist = max(curr_close * 0.006, ind["atr"])
            qty = max(1, int(risk_budget / stop_dist))

            pnl = (exit_price - curr_close) * qty if signal == "BUY" else (curr_close - exit_price) * qty
            pnl = round(pnl, 2)
            ret = pnl / equity
            returns.append(ret)
            equity = round(equity + pnl, 2)

            if pnl >= 0:
                wins += 1
                gross_profit += pnl
                current_streak = 0
            else:
                losses += 1
                gross_loss += abs(pnl)
                current_streak += 1
                max_losing_streak = max(max_losing_streak, current_streak)

            peak = max(peak, equity)
            dd_pct = ((peak - equity) / peak) * 100.0 if peak > 0 else 0.0
            max_dd = max(max_dd, dd_pct)

            ts_label = str(candles[i]["timestamp"])[:16].replace("T", " ")
            equity_curve.append({
                "date": ts_label,
                "equity": equity,
                "drawdownPercent": round(dd_pct, 2),
            })
            trades.append({
                "date": ts_label,
                "direction": signal,
                "entry": round(curr_close, 2),
                "exit": round(exit_price, 2),
                "pnl": pnl,
                "reason": f"{strategy}: RSI={ind['rsi']}, EMA20={ind['ema20']}",
            })
            i += 3
        else:
            i += 1

    total = wins + losses
    win_rate = round((wins / total) * 100.0, 1) if total > 0 else 0.0
    profit_factor = round(gross_profit / gross_loss, 2) if gross_loss > 0 else (3.0 if gross_profit > 0 else 0.0)
    if len(returns) > 1 and np.std(returns) > 1e-9:
        sharpe = round(float((np.mean(returns) / np.std(returns)) * np.sqrt(252)), 2)
    else:
        sharpe = 0.0

    return {
        "symbol": symbol,
        "strategy": strategy,
        "totalTrades": total,
        "winRate": win_rate,
        "maxDrawdownPercent": round(max_dd, 2),
        "netProfit": round(equity - initial_capital, 2),
        "sharpeRatio": sharpe,
        "profitFactor": profit_factor,
        "maxLosingStreak": max_losing_streak,
        "equityCurve": equity_curve,
        "trades": trades,
    }
