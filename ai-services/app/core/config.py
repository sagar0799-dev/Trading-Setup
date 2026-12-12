from __future__ import annotations
import json
import os
from pathlib import Path
from typing import Any, Dict


def load_ai_config() -> Dict[str, Any]:
    """Load hierarchical AI configuration from config.json and environment overrides."""
    default_path = Path(__file__).resolve().parents[2] / "config.json"
    cfg_path = Path(os.getenv("ATOS_AI_CONFIG_PATH", str(default_path)))
    with cfg_path.open("r", encoding="utf-8") as f:
        cfg: Dict[str, Any] = json.load(f)

    if os.getenv("CONFIDENCE_THRESHOLD"):
        cfg["thresholds"]["default_confidence_threshold"] = float(os.environ["CONFIDENCE_THRESHOLD"])
    if os.getenv("DEFAULT_CAPITAL"):
        cfg["thresholds"]["default_capital"] = float(os.environ["DEFAULT_CAPITAL"])
    return cfg


AI_CONFIG: Dict[str, Any] = load_ai_config()
