from __future__ import annotations
import numpy as np
from typing import List, Dict, Any
from app.core.config import AI_CONFIG


def _ema(values: np.ndarray, period: int) -> np.ndarray:
    if len(values) == 0:
        return np.array([])
    alpha = 2.0 / (period + 1.0)
    out = np.zeros_like(values, dtype=float)
    out[0] = float(values[0])
    for i in range(1, len(values)):
        out[i] = alpha * float(values[i]) + (1.0 - alpha) * out[i - 1]
    return out


def compute_all_indicators(candles: List[Dict[str, Any]]) -> Dict[str, Any]:
    """Compute configured technical indicator suite on OHLCV candle bars."""
    if not candles:
        return {}

    cfg = AI_CONFIG["indicators"]
    highs = np.array([float(c["high"]) for c in candles], dtype=float)
    lows = np.array([float(c["low"]) for c in candles], dtype=float)
    closes = np.array([float(c["close"]) for c in candles], dtype=float)
    volumes = np.array([float(c["volume"]) for c in candles], dtype=float)

    n = len(closes)
    last_close = float(closes[-1])

    ema20 = float(_ema(closes, int(cfg["ema_fast"]))[-1])
    ema50 = float(_ema(closes, int(cfg["ema_medium"]))[-1])
    ema200 = float(_ema(closes, int(cfg["ema_slow"]))[-1])

    deltas = np.diff(closes, prepend=closes[0])
    gains = np.where(deltas > 0, deltas, 0.0)
    losses = np.where(deltas < 0, -deltas, 0.0)
    rsi_period = min(int(cfg["rsi_period"]), max(1, n - 1))
    avg_gain = float(np.mean(gains[-rsi_period:])) if n > 1 else 0.0
    avg_loss = float(np.mean(losses[-rsi_period:])) if n > 1 else 0.0
    rs = avg_gain / avg_loss if avg_loss > 1e-9 else 100.0
    rsi = 100.0 - (100.0 / (1.0 + rs)) if avg_loss > 1e-9 else (100.0 if avg_gain > 0 else 50.0)

    ema_fast_arr = _ema(closes, int(cfg["macd_fast"]))
    ema_slow_arr = _ema(closes, int(cfg["macd_slow"]))
    macd_line_arr = ema_fast_arr - ema_slow_arr
    signal_arr = _ema(macd_line_arr, int(cfg["macd_signal"]))
    macd = float(macd_line_arr[-1])
    macd_signal = float(signal_arr[-1])
    macd_hist = macd - macd_signal

    bb_period = min(int(cfg["bollinger_period"]), n)
    bb_std_mult = float(cfg["bollinger_std_mult"])
    bb_window = closes[-bb_period:]
    bb_mid = float(np.mean(bb_window))
    bb_std = float(np.std(bb_window))
    bb_upper = bb_mid + bb_std_mult * bb_std
    bb_lower = bb_mid - bb_std_mult * bb_std

    typical = (highs + lows + closes) / 3.0
    vol_sum = float(np.sum(volumes))
    vwap = float(np.sum(typical * volumes) / vol_sum) if vol_sum > 0 else last_close

    prev_closes = np.roll(closes, 1)
    prev_closes[0] = closes[0]
    tr = np.maximum(highs - lows, np.maximum(np.abs(highs - prev_closes), np.abs(lows - prev_closes)))
    atr_period = min(int(cfg["atr_period"]), n)
    adx_period = min(int(cfg["adx_period"]), n)
    atr = float(np.mean(tr[-atr_period:]))

    up_move = np.diff(highs, prepend=highs[0])
    down_move = -np.diff(lows, prepend=lows[0])
    plus_dm = np.where((up_move > down_move) & (up_move > 0), up_move, 0.0)
    minus_dm = np.where((down_move > up_move) & (down_move > 0), down_move, 0.0)
    tr_sum = float(np.sum(tr[-adx_period:])) + 1e-9
    plus_di = 100.0 * float(np.sum(plus_dm[-adx_period:])) / tr_sum
    minus_di = 100.0 * float(np.sum(minus_dm[-adx_period:])) / tr_sum
    dx = 100.0 * abs(plus_di - minus_di) / (plus_di + minus_di + 1e-9)
    adx = float(np.clip(dx, 8.0, 65.0))

    hl2 = float((highs[-1] + lows[-1]) / 2.0)
    st_mult = float(cfg["supertrend_multiplier"])
    st_lower = hl2 - st_mult * atr
    supertrend_signal = "Bullish" if last_close >= ema20 and last_close > st_lower else "Bearish"

    t_len = min(int(cfg["ichimoku_tenkan"]), n)
    k_len = min(int(cfg["ichimoku_kijun"]), n)
    b_len = min(int(cfg["ichimoku_senkou_b"]), n)
    tenkan = float((np.max(highs[-t_len:]) + np.min(lows[-t_len:])) / 2.0)
    kijun = float((np.max(highs[-k_len:]) + np.min(lows[-k_len:])) / 2.0)
    senkou_a = (tenkan + kijun) / 2.0
    senkou_b = float((np.max(highs[-b_len:]) + np.min(lows[-b_len:])) / 2.0)

    prev_h = float(highs[-2] if n > 1 else highs[-1])
    prev_l = float(lows[-2] if n > 1 else lows[-1])
    prev_c = float(closes[-2] if n > 1 else closes[-1])
    pivot = (prev_h + prev_l + prev_c) / 3.0
    r1 = 2.0 * pivot - prev_l
    s1 = 2.0 * pivot - prev_h
    r2 = pivot + (prev_h - prev_l)
    s2 = pivot - (prev_h - prev_l)

    return {
        "ema20": round(ema20, 2),
        "ema50": round(ema50, 2),
        "ema200": round(ema200, 2),
        "rsi": round(rsi, 2),
        "macd": round(macd, 3),
        "macd_signal": round(macd_signal, 3),
        "macd_hist": round(macd_hist, 3),
        "bb_upper": round(bb_upper, 2),
        "bb_mid": round(bb_mid, 2),
        "bb_lower": round(bb_lower, 2),
        "vwap": round(vwap, 2),
        "atr": round(atr, 2),
        "adx": round(adx, 2),
        "supertrend": supertrend_signal,
        "ichimoku": {
            "tenkan": round(tenkan, 2),
            "kijun": round(kijun, 2),
            "senkou_a": round(senkou_a, 2),
            "senkou_b": round(senkou_b, 2),
        },
        "pivots": {
            "pp": round(pivot, 2),
            "r1": round(r1, 2),
            "r2": round(r2, 2),
            "s1": round(s1, 2),
            "s2": round(s2, 2),
        },
    }
