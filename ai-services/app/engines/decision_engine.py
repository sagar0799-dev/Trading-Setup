from __future__ import annotations
from typing import Dict, Any, List
import numpy as np
from app.core.config import AI_CONFIG
from app.agents.agents import (
    TechnicalAnalysisAgent,
    OrderFlowAgent,
    VolumeAnalysisAgent,
    HistoricalPatternAgent,
    NewsSentimentAgent,
    MarketRegimeAgent,
)


WEIGHTS = AI_CONFIG["decision_weights"]


class WeightedDecisionEngine:
    def __init__(self) -> None:
        self.tech_agent = TechnicalAnalysisAgent()
        self.flow_agent = OrderFlowAgent()
        self.vol_agent = VolumeAnalysisAgent()
        self.hist_agent = HistoricalPatternAgent()
        self.news_agent = NewsSentimentAgent()
        self.regime_agent = MarketRegimeAgent()

    def evaluate(self, payload: Dict[str, Any]) -> Dict[str, Any]:
        symbol = payload["symbol"]
        quote = payload["quote"]
        candles: List[Dict[str, Any]] = payload.get("candles", [])
        news: List[Dict[str, Any]] = payload.get("news", [])
        threshold = float(payload.get("confidence_threshold", 72.0))
        capital = float(payload.get("capital", 1_000_000.0))
        max_risk_per_trade_pct = float(payload.get("max_risk_per_trade_percent", 0.5))
        peer_context: List[Dict[str, Any]] = payload.get("peers", [])
        learned_ctx: Dict[str, Any] = payload.get("learned_context") or {}
        ltp = float(quote["ltp"])

        # Execute domain agents
        tech_score, ind, bias = self.tech_agent.run(candles, ltp)
        flow_score, flow_meta = self.flow_agent.run(quote)
        vol_score, vol_meta = self.vol_agent.run(candles, quote)
        hist_score, pattern_summary = self.hist_agent.run(candles, ind)
        news_score = self.news_agent.run(news)
        regime = self.regime_agent.run(candles, ind)

        # Blend real learned breakout pattern statistics (RVOL, compression, historical win rate)
        learned_rvol = float(learned_ctx.get("computed_rvol") or vol_meta.get("rvol", 1.0))
        if learned_rvol > float(vol_meta.get("rvol", 1.0)):
            vol_meta["rvol"] = round(learned_rvol, 2)
            vol_score = round(float(np.clip(max(vol_score, 45.0 + min(38.0, learned_rvol * 14.0)), 15.0, 96.0)), 1)
        if learned_ctx.get("volume_compression_detected") and learned_rvol >= 2.0:
            vol_score = round(min(96.0, vol_score + 5.0), 1)
            vol_meta["compression_breakout"] = True

        learned_matches = int(learned_ctx.get("matched_memories_count") or 0)
        learned_wr = max(
            float(learned_ctx.get("historical_win_rate_percent") or 0.0),
            float(learned_ctx.get("best_archetype_win_rate") or 0.0),
        )
        if learned_matches > 0 and learned_wr > 0.0:
            hist_score = round(float(np.clip((hist_score * 0.45) + (learned_wr * 0.55), 0.0, 96.0)), 1)
            arch_name = learned_ctx.get("best_archetype_name") or "Learned Breakout"
            pattern_summary = f"{pattern_summary} | Matched '{arch_name}' ({learned_matches} memories, WR {learned_wr:.1f}%)"

        prev_close = float(quote.get("previous_close", ltp)) or ltp
        day_chg_pct = ((ltp - prev_close) / prev_close) * 100.0
        vwap = float(ind.get("vwap", ltp))
        early_breakout = bool(learned_ctx.get("is_early_breakout_zone", False))
        overextended = bool(learned_ctx.get("is_overextended", False))
        pa_adjust = 8.0 if (early_breakout and bias == "BUY") else (-16.0 if overextended else 0.0)
        price_action_score = round(float(np.clip(55.0 + (6.0 if ltp > vwap else -6.0) + day_chg_pct * 9.0 + pa_adjust, 20.0, 95.0)), 1)
        market_trend_score = 80.0 if regime == "Bull" else 38.0 if regime in ("Bear", "Crash") else 60.0
        sector_score = round(float(np.clip((news_score + market_trend_score) / 2.0, 25.0, 92.0)), 1)

        atr = float(ind.get("atr", ltp * 0.008)) or (ltp * 0.008)
        atr_pct = (atr / ltp) * 100.0
        volatility_score = 42.0 if overextended else (78.0 if 0.3 <= atr_pct <= 1.8 else 52.0)

        sl_dist = max(atr * 1.15, ltp * 0.006)
        tgt_dist = sl_dist * 2.2
        if bias == "SELL":
            entry = round(ltp, 2)
            sl = round(ltp + sl_dist, 2)
            target = round(ltp - tgt_dist, 2)
        else:
            entry = round(ltp, 2)
            sl = round(ltp - sl_dist, 2)
            target = round(ltp + tgt_dist, 2)

        rr_ratio = round(tgt_dist / sl_dist, 2) if sl_dist > 0 else 0.0
        rr_score = 86.0 if rr_ratio >= 2.0 else 60.0
        ai_confidence = round((tech_score + vol_score + flow_score + hist_score + news_score) / 5.0, 1)

        scores = {
            "technical": tech_score,
            "price_action": price_action_score,
            "volume": vol_score,
            "order_flow": flow_score,
            "historical": hist_score,
            "news": news_score,
            "market_trend": market_trend_score,
            "sector": sector_score,
            "volatility": volatility_score,
            "risk_reward": rr_score,
            "ai_confidence": ai_confidence,
        }

        total_weight = sum(WEIGHTS.values())
        final_score = round(sum(scores[k] * WEIGHTS[k] for k in WEIGHTS) / total_weight, 1)

        rvol = float(vol_meta.get("rvol", 1.0))
        imbalance = float(flow_meta.get("imbalance_pct", 0.0))
        max_loss_inr = round(capital * (max_risk_per_trade_pct / 100.0), 2)

        # ---- Strict Decision Hierarchy (1..9) ----
        cap_preserve_ok = regime != "Crash" and atr_pct <= 3.0 and not overextended
        risk_ok = rr_ratio >= 1.8 and max_loss_inr <= capital * 0.01
        context_ok = regime in ("Bull", "Bear", "Sideways") and (
            (bias == "BUY" and regime != "Bear") or (bias == "SELL" and regime != "Bull") or bias == "NEUTRAL"
        )
        news_ok = not (bias == "BUY" and news_score < 42.0) and not (bias == "SELL" and news_score > 72.0)
        hist_ok = hist_score >= 60.0
        flow_ok = (bias == "BUY" and imbalance >= 0.0) or (bias == "SELL" and imbalance <= 0.0)
        vol_ok = rvol >= 1.15 or vol_score >= 68.0
        tech_ok = bias in ("BUY", "SELL") and tech_score >= 65.0

        all_critical_pass = (
            cap_preserve_ok
            and risk_ok
            and context_ok
            and news_ok
            and hist_ok
            and flow_ok
            and vol_ok
            and tech_ok
            and final_score >= threshold
        )

        decision = bias if all_critical_pass else "NO TRADE"

        decision_hierarchy = [
            {"step": 1, "name": "Capital Preservation", "status": "PASS" if cap_preserve_ok else "FAIL", "detail": f"Regime={regime}, ATR%={atr_pct:.2f}%"},
            {"step": 2, "name": "Risk Management", "status": "PASS" if risk_ok else "FAIL", "detail": f"R:R=1:{rr_ratio}, MaxLoss=INR {max_loss_inr:,.2f}"},
            {"step": 3, "name": "Market Context", "status": "PASS" if context_ok else "FAIL", "detail": f"Regime={regime}, SectorScore={sector_score}%"},
            {"step": 4, "name": "News & Sentiment", "status": "PASS" if news_ok else "FAIL", "detail": f"NewsScore={news_score}% ({len(news)} articles)"},
            {"step": 5, "name": "Historical Probability", "status": "PASS" if hist_ok else "FAIL", "detail": pattern_summary},
            {"step": 6, "name": "Order Flow", "status": "PASS" if flow_ok else "FAIL", "detail": f"Bid/Ask Imbalance={imbalance:+.1f}%"},
            {"step": 7, "name": "Volume Analysis", "status": "PASS" if vol_ok else "FAIL", "detail": f"RVOL={rvol}x, VolumeScore={vol_score}%"},
            {"step": 8, "name": "Technical Analysis", "status": "PASS" if tech_ok else "FAIL", "detail": f"Bias={bias}, RSI={ind.get('rsi')}, SuperTrend={ind.get('supertrend')}"},
            {"step": 9, "name": "Trade Execution", "status": "READY" if decision != "NO TRADE" else "BLOCKED (NO TRADE)", "detail": f"Final Score {final_score}% vs Threshold {threshold}%"},
        ]

        # ---- 11-Question Professional Trader Checklist ----
        trader_checklist = [
            {"question": "Is the overall market bullish, bearish, or sideways?", "status": "PASS" if regime != "Crash" else "FAIL", "answer": f"Market regime is {regime} (Trend Score: {market_trend_score}%)."},
            {"question": "Is the sector strong or weak?", "status": "PASS" if sector_score >= 60 else "UNCERTAIN", "answer": f"Sector strength is {sector_score}% ({'Strong' if sector_score >= 65 else 'Moderate/Weak'})."},
            {"question": "Is there any important news affecting this stock?", "status": "PASS" if news_ok else "FAIL", "answer": f"Evaluated {len(news)} news items; News Score {news_score}%."},
            {"question": "Are buyers stronger than sellers?", "status": "PASS" if flow_ok else "UNCERTAIN", "answer": f"Order flow bid/ask imbalance is {imbalance:+.1f}% (Buyer Qty {flow_meta.get('buyer_qty')}, Seller Qty {flow_meta.get('seller_qty')})."},
            {"question": "Is the breakout supported by volume?", "status": "PASS" if vol_ok else "FAIL", "answer": f"Relative volume is {rvol}x average (Volume Score {vol_score}%)."},
            {"question": "Has a similar setup worked historically?", "status": "PASS" if hist_ok else "UNCERTAIN", "answer": pattern_summary},
            {"question": "What is the probability of success?", "status": "PASS" if final_score >= threshold else "FAIL", "answer": f"Composite probability/confidence score is {final_score}% (threshold {threshold}%)."},
            {"question": "What is the expected risk/reward ratio?", "status": "PASS" if rr_ratio >= 1.8 else "FAIL", "answer": f"Expected R:R is 1:{rr_ratio} (Entry {entry}, SL {sl}, Target {target})."},
            {"question": "What is the maximum possible loss?", "status": "PASS", "answer": f"Capped at INR {max_loss_inr:,.2f} ({max_risk_per_trade_pct}% of capital per trade; 1% daily hard stop)."},
            {"question": "Does this trade fit today's market regime?", "status": "PASS" if context_ok else "FAIL", "answer": f"{bias} direction {'aligns with' if context_ok else 'conflicts with'} {regime} regime."},
            {"question": "Should I trade at all?", "status": "PASS" if decision != "NO TRADE" else "FAIL", "answer": f"Decision: {decision}. {'High-probability confluence confirmed.' if decision != 'NO TRADE' else 'Uncertainty detected — capital preserved with NO TRADE.'}"},
        ]

        if peer_context:
            sorted_peers = sorted(peer_context, key=lambda p: float(p.get("score", 0)), reverse=True)
            top_peer = sorted_peers[0]
            peer_note = (
                f"Ranked against {len(peer_context)} tracked NSE peers (top peer: {top_peer.get('symbol')} at {top_peer.get('score')}%). "
                f"{symbol} scored {final_score}% with RVOL {rvol}x and order-flow imbalance {imbalance:+.1f}%."
            )
        else:
            peer_note = f"{symbol} scored {final_score}% against the {threshold}% institutional quality threshold across all tracked NSE symbols."

        failed_steps = [s["name"] for s in decision_hierarchy if s["status"] == "FAIL"]
        structured_rationale = {
            "why_selected": (
                f"{symbol} was evaluated for a {bias} setup at INR {entry} based on multi-factor confluence ({final_score}%)."
                if decision != "NO TRADE"
                else f"{symbol} was rejected (NO TRADE) because critical gates failed: {', '.join(failed_steps) or 'Score below threshold'}."
            ),
            "why_better_than_peers": peer_note,
            "supporting_evidence": f"Regime={regime}, RSI={ind.get('rsi')}, SuperTrend={ind.get('supertrend')}, VWAP={vwap}, RVOL={rvol}x, OrderFlow={imbalance:+.1f}%, {pattern_summary}.",
            "risks_existing": f"Intraday volatility ATR=INR {atr:.2f} ({atr_pct:.2f}%), potential macro/sector reversal, and liquidity slippage.",
            "invalidation_conditions": f"Setup is invalidated immediately if price breaches Stop-Loss INR {sl} or Order Flow flips opposite ({'below -5%' if bias == 'BUY' else 'above +5%'}).",
            "exit_conditions": f"Hard Stop-Loss at INR {sl}, Trailing Stop activation past +0.5% move, Target exit at INR {target}, or forced flat before market close / 1% daily loss / 3-4% daily target.",
            "learning_takeaway": "Post-trade outcome, RVOL confirmation, order-flow delta, and regime alignment will be indexed by LearningAgent to recalibrate factor confidence.",
        }

        if decision == "NO TRADE":
            reason = (
                f"NO TRADE on {symbol}: {structured_rationale['why_selected']} "
                f"(Score {final_score}% vs {threshold}%, RVOL={rvol}x, Imbalance={imbalance:+.1f}%)."
            )
        else:
            reason = (
                f"{symbol} {decision} approved across all 9 hierarchy gates: Score {final_score}% >= {threshold}%, "
                f"Regime={regime}, RVOL={rvol}x, Imbalance={imbalance:+.1f}%, R:R=1:{rr_ratio}."
            )

        return {
            "symbol": symbol,
            "scores": scores,
            "final_score": final_score,
            "decision": decision,
            "market_regime": regime,
            "suggested_entry": entry,
            "suggested_stop_loss": sl,
            "suggested_target": target,
            "human_explanation": reason,
            "indicators": ind,
            "order_flow": flow_meta,
            "volume": vol_meta,
            "pattern_summary": pattern_summary,
            "decision_hierarchy": decision_hierarchy,
            "trader_checklist": trader_checklist,
            "structured_rationale": structured_rationale,
        }
