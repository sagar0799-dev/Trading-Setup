try:
    from mcp.server.mcpserver import MCPServer as FastMCP
except ImportError:
    from mcp.server.fastmcp import FastMCP

from src.tools.trading_tools import TradingMcpService

mcp = FastMCP("ATOS-Trading-MCP")
svc = TradingMcpService()


# Market Tools
@mcp.tool()
def get_stock_price(symbol: str):
    """Get live LTP, OHLC, VWAP, and trend for an NSE stock symbol."""
    return svc.get_stock_price(symbol)


@mcp.tool()
def get_market_depth(symbol: str):
    """Get 5-level bid/ask market depth and order flow imbalance."""
    return svc.get_market_depth(symbol)


@mcp.tool()
def get_live_volume(symbol: str):
    """Get live traded volume, VWAP, and open interest."""
    return svc.get_live_volume(symbol)


@mcp.tool()
def get_order_book():
    """Get current Shoonya order book with payloads and statuses."""
    return svc.get_order_book()


# Historical Tools
@mcp.tool()
def get_history(symbol: str, timeframe: str = "1d", count: int = 100):
    """Get locally cached historical OHLCV bars."""
    return svc.get_history(symbol, timeframe, count)


@mcp.tool()
def get_intraday(symbol: str, interval: str = "5m"):
    """Get intraday 5m OHLCV bars."""
    return svc.get_intraday(symbol, interval)


@mcp.tool()
def get_delivery_data(symbol: str):
    """Get NSE Bhavcopy delivery percentage."""
    return svc.get_delivery_data(symbol)


@mcp.tool()
def get_corporate_actions(symbol: str):
    """Get NSE corporate actions for symbol."""
    return svc.get_corporate_actions(symbol)


# News Tools
@mcp.tool()
def get_news(symbol: str):
    """Get company-specific news and sentiment."""
    return svc.get_news(symbol)


@mcp.tool()
def get_market_news():
    """Get macro & market-wide news."""
    return svc.get_market_news()


@mcp.tool()
def get_sector_news(sector: str):
    """Get sector-specific news."""
    return svc.get_sector_news(sector)


@mcp.tool()
def analyze_sentiment(headline: str, summary: str = ""):
    """Run LLM/NLP sentiment & impact horizon classification."""
    return svc.analyze_sentiment(headline, summary)


# Pattern Tools
@mcp.tool()
def find_similar_patterns(symbol: str):
    """Find historical occurrences and win-rate of current setup."""
    return svc.find_similar_patterns(symbol)


@mcp.tool()
def backtest_strategy(symbol: str, strategy: str = "AdaptiveMultiFactor", lookback_days: int = 30):
    """Backtest a quantitative strategy on historical bars."""
    return svc.backtest_strategy(symbol, strategy, lookback_days)


@mcp.tool()
def calculate_probability(symbol: str):
    """Calculate setup probability score."""
    return svc.calculate_probability(symbol)


# Risk Tools
@mcp.tool()
def calculate_position_size(capital: float, risk_percent: float, entry_price: float, stop_loss: float):
    """Calculate risk-capped share quantity."""
    return svc.calculate_position_size(capital, risk_percent, entry_price, stop_loss)


@mcp.tool()
def can_trade():
    """Verify kill switch, 1% daily loss limit, and 3-4% daily target gate."""
    return svc.can_trade()


@mcp.tool()
def daily_loss():
    """Get today's P&L, risk used %, and daily loss remaining."""
    return svc.daily_loss()


@mcp.tool()
def expected_risk_reward(entry_price: float, stop_loss: float, target_price: float):
    """Compute Risk-to-Reward ratio."""
    return svc.expected_risk_reward(entry_price, stop_loss, target_price)


# Execution Tools (Never bypass Risk Engine)
@mcp.tool()
def place_order(symbol: str, direction: str, entry_price: float, stop_loss: float, target_price: float, confidence_score: float = 80.0):
    """Submit an order strictly through the non-bypassable Risk Management Engine and Shoonya gateway."""
    return svc.place_order(symbol, direction, entry_price, stop_loss, target_price, confidence_score)


@mcp.tool()
def modify_order(order_id: str, new_price: float):
    """Modify an active order."""
    return svc.modify_order(order_id, new_price)


@mcp.tool()
def cancel_order(order_id: str):
    """Cancel an active order."""
    return svc.cancel_order(order_id)


@mcp.tool()
def exit_position(position_id: str, reason: str = "MCP Exit"):
    """Exit an open position."""
    return svc.exit_position(position_id, reason)


if __name__ == "__main__":
    mcp.run()
