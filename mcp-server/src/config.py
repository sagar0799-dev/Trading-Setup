from __future__ import annotations
import json
import os
from pathlib import Path
from typing import Any, Dict


def load_mcp_config() -> Dict[str, Any]:
    """Load MCP Server configuration from config.json and environment variable overrides."""
    default_path = Path(__file__).resolve().parents[1] / "config.json"
    cfg_path = Path(os.getenv("ATOS_MCP_CONFIG_PATH", str(default_path)))
    with cfg_path.open("r", encoding="utf-8") as f:
        cfg: Dict[str, Any] = json.load(f)

    if os.getenv("ATOS_BACKEND_URL"):
        cfg["backend_url"] = os.environ["ATOS_BACKEND_URL"]
    if os.getenv("AI_SERVICE_URL"):
        cfg["ai_service_url"] = os.environ["AI_SERVICE_URL"]
    if os.getenv("ATOS_MCP_TIMEOUT"):
        cfg["timeout_seconds"] = float(os.environ["ATOS_MCP_TIMEOUT"])
    if os.getenv("ATOS_MCP_RETRIES"):
        cfg["retry_count"] = int(os.environ["ATOS_MCP_RETRIES"])
    return cfg


MCP_CONFIG: Dict[str, Any] = load_mcp_config()
