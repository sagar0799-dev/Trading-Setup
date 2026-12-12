from __future__ import annotations
from typing import Dict, Any, List, Tuple
import numpy as np
from app.core.indicators import compute_all_indicators


class TechnicalAnalysisAgent:
    def run(self, candles: List[Dict[str, Any]], ltp: float) -> Tuple[float, Dict[str, Any], str]:
        ind = compute_all_indicators(candles)
        if not ind:
            return 50.0, {}, "Neutral"

        score = 50.0
        if ltp > ind["ema20"] > ind["ema50"]:
            score += 18.0
        elif ltp < ind["ema20"] < ind["ema50"]:
            score -= 12.0

        if ind["ema50"] > ind["ema200"]:
            score += 7.0

        rsi = ind["rsi"]
        if 52.0 <= rsi <= 70.0:
            score += 10.0
        elif rsi > 78.0:
            score -= 8.0
        elif 30.0 <= rsi <= 45.0:
            score += 4.0

        if ind["macd_hist"] > 0:
            score += 8.0
        if ind["supertrend"] == "Bullish":
            score += 7.0
        if ltp > ind["vwap"]:
            score += 6.0
        if ind["adx"] >= 22.0:
            score += 5.0

        strong_bull_momentum = ltp > ind["ema20"] and ltp > ind["vwap"] and ind["macd_hist"] > 0 and rsi >= 54.0
        strong_bear_momentum = ltp < ind["ema20"] and ltp < ind["vwap"] and ind["macd_hist"] < 0 and rsi <= 46.0
        bias = (
            "BUY"
            if (ltp >= ind["ema20"] and ind["supertrend"] == "Bullish") or strong_bull_momentum
            else "SELL"
            if (ltp < ind["ema20"] and ind["macd_hist"] < 0) or strong_bear_momentum
            else "NEUTRAL"
        )
        return round(float(np.clip(score, 10.0, 96.0)), 1), ind, bias


class OrderFlowAgent:
    def run(self, quote: Dict[str, Any]) -> Tuple[float, Dict[str, Any]]:
        buy_q = float(quote.get("total_buy_qty", 0))
        sell_q = float(quote.get("total_sell_qty", 0))
        imbalance = float(quote.get("bid_ask_imbalance", 0))

        total = buy_q + sell_q
        if total > 0 and imbalance == 0:
            imbalance = ((buy_q - sell_q) / total) * 100.0

        aggressive_buyers = imbalance > 8.0
        aggressive_sellers = imbalance < -8.0
        score = 50.0 + imbalance * 1.45
        return round(float(np.clip(score, 15.0, 95.0)), 1), {
            "buyer_qty": buy_q,
            "seller_qty": sell_q,
            "imbalance_pct": round(imbalance, 2),
            "aggressive_buyers": aggressive_buyers,
            "aggressive_sellers": aggressive_sellers,
        }


class VolumeAnalysisAgent:
    def run(self, candles: List[Dict[str, Any]], quote: Dict[str, Any]) -> Tuple[float, Dict[str, Any]]:
        if len(candles) < 5:
            return 55.0, {"rvol": 1.0, "spike": False, "delivery_pct": 45.0}

        vols = np.array([float(c["volume"]) for c in candles], dtype=float)
        non_zero = vols[vols > 0]
        if len(non_zero) < 2:
            return 50.0, {"rvol": 1.0, "volume_spike": False, "delivery_pct": 45.0, "accumulation": False}

        avg_vol = float(np.mean(non_zero[:-1]))
        latest_vol = float(non_zero[-1])
        rvol = latest_vol / max(1.0, avg_vol)
        delivery_pct = float(candles[-1].get("delivery_percent", 45.0))
        spike = rvol >= 1.5

        score = 45.0 + min(35.0, rvol * 16.0) + (8.0 if delivery_pct >= 45.0 else 0.0)
        return round(float(np.clip(score, 15.0, 96.0)), 1), {
            "rvol": round(rvol, 2),
            "volume_spike": spike,
            "delivery_pct": round(delivery_pct, 2),
            "accumulation": rvol >= 1.3 and float(candles[-1]["close"]) >= float(candles[-1]["open"]),
        }


class HistoricalPatternAgent:
    def run(self, candles: List[Dict[str, Any]], ind: Dict[str, Any]) -> Tuple[float, str]:
        if len(candles) < 30:
            return 0.0, "No Matching Historical Pattern Found (insufficient historical candles)"

        closes = np.array([float(c["close"]) for c in candles], dtype=float)
        # Measure 3-bar forward directional continuation expectancy when prior 3-bar momentum matches
        horizon = 3
        lookback = 3
        if len(closes) > horizon + lookback + 2:
            matched_returns = []
            for idx in range(lookback, len(closes) - horizon):
                prior_ret = (closes[idx] - closes[idx - lookback]) / max(1e-6, closes[idx - lookback])
                fwd_ret = (closes[idx + horizon] - closes[idx]) / max(1e-6, closes[idx]) * 100.0
                if abs(prior_ret) > 0.0005:
                    aligned_ret = fwd_ret if prior_ret > 0 else -fwd_ret
                    matched_returns.append(aligned_ret)
            returns = np.array(matched_returns, dtype=float) if len(matched_returns) >= 8 else (
                (np.diff(closes) / np.where(closes[:-1] > 0, closes[:-1], 1.0)) * 100.0
            )
        else:
            returns = (np.diff(closes) / np.where(closes[:-1] > 0, closes[:-1], 1.0)) * 100.0

        pos_returns = returns[returns > 0]
        neg_returns = returns[returns < 0]
        total_bars = len(returns)
        win_rate = round((len(pos_returns) / max(1, total_bars)) * 100.0, 1)
        avg_gain = round(float(np.mean(pos_returns)), 2) if len(pos_returns) > 0 else 0.0
        avg_loss = round(float(np.mean(np.abs(neg_returns))), 2) if len(neg_returns) > 0 else 0.0
        profit_factor = (avg_gain * len(pos_returns)) / max(0.01, avg_loss * max(1, len(neg_returns)))
        pf_bonus = float(np.clip((profit_factor - 1.0) * 14.0, -8.0, 16.0))
        prob_score = round(float(np.clip(win_rate + pf_bonus, 0.0, 95.0)), 1)

        summary = (
            f"Evaluated {total_bars} historical setups | Win Rate: {win_rate}% | "
            f"Avg Gain: {avg_gain}% | Avg Loss: {avg_loss}% | PF: {profit_factor:.2f} | Score: {prob_score}%"
        )
        return prob_score, summary


class NewsSentimentAgent:
    POSITIVE_WORDS = {"growth", "expands", "deal", "surge", "accommodative", "strong", "profit", "beat", "upgrade", "5g"}
    NEGATIVE_WORDS = {"headwinds", "loss", "drop", "slump", "pressure", "downgrade", "crash", "regulatory", "fraud", "cut"}

    def analyze_headline(self, text: str) -> Dict[str, Any]:
        tokens = set(text.lower().replace(",", " ").replace(".", " ").split())
        pos_hits = len(tokens & self.POSITIVE_WORDS)
        neg_hits = len(tokens & self.NEGATIVE_WORDS)
        raw = (pos_hits - neg_hits) * 0.32
        score = float(np.clip(raw, -1.0, 1.0))
        sentiment = "Positive" if score > 0.15 else "Negative" if score < -0.15 else "Neutral"
        return {
            "sentiment": sentiment,
            "score": round(score, 2),
            "short_term_impact": sentiment,
            "medium_term_impact": sentiment if abs(score) > 0.3 else "Neutral",
            "long_term_impact": "Positive" if score > 0.4 else "Neutral",
        }

    def run(self, news: List[Dict[str, Any]]) -> float:
        if not news:
            return 60.0
        scores = []
        for item in news:
            if "sentiment_score" in item and item["sentiment_score"] is not None:
                scores.append(float(item["sentiment_score"]))
            else:
                res = self.analyze_headline(item.get("title", ""))
                scores.append(res["score"])
        avg = float(np.mean(scores))
        return round(float(np.clip(55.0 + avg * 40.0, 15.0, 95.0)), 1)


class MarketRegimeAgent:
    def run(self, candles: List[Dict[str, Any]], ind: Dict[str, Any]) -> str:
        if len(candles) < 10:
            return "Sideways"
        closes = np.array([float(c["close"]) for c in candles], dtype=float)
        ret_std = float(np.std(np.diff(closes) / closes[:-1])) * 100.0
        pct_change = ((closes[-1] - closes[0]) / closes[0]) * 100.0

        if pct_change <= -3.5 and ret_std > 0.6:
            return "Crash"
        if ret_std > 0.85:
            return "HighlyVolatile"
        if pct_change >= 0.8 and ind.get("ema20", 0) >= ind.get("ema50", 0):
            return "Bull"
        if pct_change <= -0.8 and ind.get("ema20", 0) <= ind.get("ema50", 0):
            return "Bear"
        return "Sideways"
