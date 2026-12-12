from fastapi import FastAPI
from pydantic import BaseModel
from typing import List, Dict, Any, Optional
from app.engines.decision_engine import WeightedDecisionEngine
from app.engines.backtest_engine import run_backtest
from app.engines.assistant_engine import answer_trading_question
from app.agents.agents import NewsSentimentAgent

app = FastAPI(title="ATOS AI Services", version="1.0.0")
decision_engine = WeightedDecisionEngine()
sentiment_agent = NewsSentimentAgent()


class AnalyzeRequest(BaseModel):
    symbol: str
    quote: Dict[str, Any]
    candles: List[Dict[str, Any]] = []
    news: List[Dict[str, Any]] = []
    confidence_threshold: float = 72.0
    capital: float = 1_000_000.0
    max_risk_per_trade_percent: float = 0.5
    peers: List[Dict[str, Any]] = []


class BacktestRequest(BaseModel):
    symbol: str
    strategy: str = "AdaptiveMultiFactor"
    initial_capital: float = 1_000_000.0
    confidence_threshold: float = 72.0
    candles: List[Dict[str, Any]] = []


class AssistantRequest(BaseModel):
    question: str
    context: Dict[str, Any] = {}


class SentimentRequest(BaseModel):
    title: str
    summary: Optional[str] = ""


@app.get("/health")
def health() -> Dict[str, str]:
    return {"status": "healthy", "service": "ATOS.AiServices"}


@app.post("/api/v1/analyze")
def analyze(req: AnalyzeRequest) -> Dict[str, Any]:
    return decision_engine.evaluate(req.model_dump())


@app.post("/api/v1/backtest")
def backtest(req: BacktestRequest) -> Dict[str, Any]:
    return run_backtest(req.model_dump())


@app.post("/api/v1/assistant/query")
def assistant_query(req: AssistantRequest) -> Dict[str, str]:
    return {"answer": answer_trading_question(req.question, req.context)}


@app.post("/api/v1/sentiment")
def analyze_sentiment(req: SentimentRequest) -> Dict[str, Any]:
    return sentiment_agent.analyze_headline(f"{req.title} {req.summary or ''}")
