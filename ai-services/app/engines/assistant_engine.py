from __future__ import annotations
from typing import Dict, Any, List


def answer_trading_question(question: str, context: Dict[str, Any]) -> str:
    q = question.lower().strip()
    decisions: List[Dict[str, Any]] = context.get("decisions", [])
    learning: List[Dict[str, Any]] = context.get("learning", [])
    orders: List[Dict[str, Any]] = context.get("orders", [])

    if "highest confidence" in q or "best trade" in q:
        if not decisions:
            return "No trade decisions have been evaluated yet today."
        top = max(decisions, key=lambda d: float(d.get("finalScore", 0)))
        return (
            f"Today's highest confidence setup is **{top.get('symbol')}** with a score of "
            f"**{top.get('finalScore')}%** (Decision: **{top.get('decision')}**). "
            f"Reasoning: {top.get('humanExplanation')}"
        )

    if "low volume" in q or "losing trades" in q:
        low_vol_losses = [
            l for l in learning
            if str(l.get("outcome", "")).upper() == "LOSS"
            and ("low volume" in str(l.get("lessonsLearned", "")).lower() or "rvol" in str(l.get("lessonsLearned", "")).lower())
        ]
        if not low_vol_losses:
            return "No losing trades caused by low volume were found in the learning journal."
        lines = [
            f"- **{l['symbol']}** ({l['direction']}): P&L INR {l['pnl']} ({l['pnlPercent']}%) — {l['lessonsLearned']}"
            for l in low_vol_losses
        ]
        return f"Found **{len(low_vol_losses)}** losing trade(s) attributed to low volume:\n" + "\n".join(lines)

    if "rejected" in q or "no trade" in q:
        rejected = [d for d in decisions if not d.get("riskApproved", True) or str(d.get("decision", "")).upper() == "NOTRADE"]
        rejected_orders = [o for o in orders if str(o.get("status", "")).lower() == "rejected"]
        parts = []
        for d in rejected[:4]:
            parts.append(f"- **{d['symbol']}** (Score {d.get('finalScore')}%): {d.get('riskRejectionReason') or d.get('humanExplanation')}")
        for o in rejected_orders[:3]:
            parts.append(f"- **Order {o['symbol']}** rejected: {o.get('rejectionReason')}")
        return "Blocked / NO TRADE evaluations:\n" + ("\n".join(parts) if parts else "No rejected trades recorded.")

    # Symbol-specific lookup (e.g. "Why did we buy Reliance?")
    for d in decisions:
        sym = str(d.get("symbol", "")).lower()
        if sym and sym in q:
            return (
                f"**{d['symbol']}** ({d.get('decision')}, Score {d.get('finalScore')}%, Risk Approved: {d.get('riskApproved')}): "
                f"{d.get('humanExplanation')}"
            )

    for l in learning:
        sym = str(l.get("symbol", "")).lower()
        if sym and sym in q:
            return (
                f"Historical trade on **{l['symbol']}** ({l.get('outcome')}, P&L INR {l.get('pnl')}): "
                f"{l.get('whyTaken')} | Lesson: {l.get('lessonsLearned')}"
            )

    return (
        f"Analyzed {len(decisions)} recent decisions and {len(learning)} completed trades. "
        "Ask about a specific symbol (e.g. 'Why did we buy Reliance?'), 'highest confidence trade', "
        "'rejected trades', or 'losing trades caused by low volume'."
    )
