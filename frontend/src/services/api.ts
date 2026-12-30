import * as signalR from '@microsoft/signalr';
import type {
  AgentState,
  AuthenticatedOperator,
  BacktestResult,
  BackgroundServiceHealth,
  DailyWinnersReport,
  DashboardDto,
  DataSourceState,
  DiscoveredPattern,
  GrowwConnectionStatus,
  LivePositionCard,
  MarketCandle,
  MarketCloseReport,
  MarketIntelligenceSnapshot,
  MarketMemoryRecord,
  MarketQuoteSnapshot,
  MicrosoftAuthConfig,
  PaperTradingSummary,
  PortfolioAllocationPlan,
  RotationRecommendation,
  ShoonyaConnectionStatus,
  SimilarPatternSearchResult,
  SystemEvent,
  SystemSettings,
  TimeTravelSession,
  TradeDecision,
  TradeLearningRecord,
  TradeLedgerEntry,
  TradeOrder,
} from '../types/atos';

const API_BASE = import.meta.env.VITE_API_URL || '';

type TokenProvider = () => Promise<string | null>;
let authTokenProvider: TokenProvider | null = null;

export function setAuthTokenProvider(provider: TokenProvider | null) {
  authTokenProvider = provider;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const token = path === '/api/auth/config' ? null : await authTokenProvider?.().catch(() => null);
  const authHeader: Record<string, string> = token ? { Authorization: `Bearer ${token}` } : {};

  const res = await fetch(`${API_BASE}${path}`, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...authHeader, ...(init?.headers || {}) },
  });
  if (!res.ok) {
    throw new Error(`API ${path} failed (${res.status})`);
  }
  return res.json();
}

export const api = {
  getAuthConfig: () => request<MicrosoftAuthConfig>('/api/auth/config'),
  getAuthMe: () => request<AuthenticatedOperator>('/api/auth/me'),
  getDashboard: () => request<DashboardDto>('/api/dashboard'),
  toggleKillSwitch: (activate: boolean, reason = 'Operator Override') =>
    request<{ killSwitchActive: boolean }>('/api/dashboard/kill-switch', {
      method: 'POST',
      body: JSON.stringify({ activate, reason }),
    }),
  toggleAutoTrading: (enable: boolean) =>
    request<{ autoTradingEnabled: boolean; paperTradingMode: boolean; paperTradingStarted: boolean }>(
      '/api/dashboard/auto-trading',
      {
        method: 'POST',
        body: JSON.stringify({ enable }),
      },
    ),
  getCandles: (symbol: string, timeframe = '5m', count = 100) =>
    request<MarketCandle[]>(`/api/dashboard/candles/${symbol}?timeframe=${timeframe}&count=${count}`),
  getScanner: () => request<MarketQuoteSnapshot[]>('/api/scanner'),
  analyzeSymbol: (symbol: string, execute = false) =>
    request<TradeDecision>(`/api/scanner/analyze/${symbol}?execute=${execute}`, { method: 'POST' }),
  analyzeAllSymbols: (execute = false) =>
    request<{ analyzedCount: number; quotes: MarketQuoteSnapshot[]; decisions: TradeDecision[] }>(
      `/api/scanner/analyze-all?execute=${execute}`,
      { method: 'POST' },
    ),
  getDecisions: (limit = 50) => request<TradeDecision[]>(`/api/decisions?limit=${limit}`),
  getOrders: (status?: string) =>
    request<TradeOrder[]>(status ? `/api/orders?status=${status}` : '/api/orders'),
  placeOrder: (body: {
    symbol: string;
    direction: number;
    entryPrice: number;
    stopLoss: number;
    targetPrice: number;
    confidenceScore: number;
  }) => request<TradeOrder>('/api/orders', { method: 'POST', body: JSON.stringify(body) }),
  closePosition: (id: string, reason = 'Manual Exit') =>
    request(`/api/positions/${id}/close`, { method: 'POST', body: JSON.stringify({ reason }) }),
  getAgents: () => request<AgentState[]>('/api/agents'),
  triggerAgent: (name: string) =>
    request<AgentState>(`/api/agents/${encodeURIComponent(name)}/trigger`, { method: 'POST' }),
  getDataSources: () => request<DataSourceState[]>('/api/data-sources'),
  refreshDataSources: () => request('/api/data-sources/refresh', { method: 'POST' }),
  getEvents: (limit = 150) => request<SystemEvent[]>(`/api/events?limit=${limit}`),
  getTimeTravel: (date?: string) =>
    request<TimeTravelSession>(date ? `/api/time-travel?date=${date}` : '/api/time-travel'),
  getLearning: (search = '') =>
    request<TradeLearningRecord[]>(search ? `/api/learning?search=${encodeURIComponent(search)}` : '/api/learning'),
  runBacktest: (body: {
    symbol: string;
    strategy: string;
    lookbackDays: number;
    initialCapital: number;
    confidenceThreshold: number;
  }) => request<BacktestResult>('/api/backtest', { method: 'POST', body: JSON.stringify(body) }),
  askAssistant: (question: string) =>
    request<{ question: string; answer: string }>('/api/assistant/ask', {
      method: 'POST',
      body: JSON.stringify({ question }),
    }),
  getSettings: () => request<SystemSettings>('/api/settings'),
  updateSettings: (settings: SystemSettings) =>
    request<SystemSettings>('/api/settings', { method: 'PUT', body: JSON.stringify(settings) }),
  getShoonyaStatus: () => request<ShoonyaConnectionStatus>('/api/broker/shoonya/status'),
  connectShoonya: (body: {
    userId?: string;
    password?: string;
    vendorCode?: string;
    apiKey?: string;
    totpSecret?: string;
    otpCode?: string;
    forceLiveAuth: boolean;
    enableAutoTrading?: boolean;
  }) =>
    request<{
      success: boolean;
      message: string;
      autoTradingEnabled?: boolean;
      paperTradingMode?: boolean;
      status: ShoonyaConnectionStatus;
    }>('/api/broker/shoonya/connect', {
      method: 'POST',
      body: JSON.stringify(body),
    }),
  disconnectShoonya: () => request<ShoonyaConnectionStatus>('/api/broker/shoonya/disconnect', { method: 'POST' }),
  getGrowwStatus: () => request<GrowwConnectionStatus>('/api/broker/groww/status'),
  connectGroww: (body: { accessToken?: string; segment?: string }) =>
    request<{ success: boolean; message: string; status: GrowwConnectionStatus }>('/api/broker/groww/connect', {
      method: 'POST',
      body: JSON.stringify(body),
    }),
  disconnectGroww: () => request<GrowwConnectionStatus>('/api/broker/groww/disconnect', { method: 'POST' }),
  getPortfolioAllocation: () => request<PortfolioAllocationPlan>('/api/portfolio/allocation'),
  getRotations: () => request<RotationRecommendation[]>('/api/portfolio/rotations'),
  getPaperSummary: () => request<PaperTradingSummary>('/api/portfolio/paper-summary'),
  startPaperTrading: () => request<PaperTradingSummary>('/api/portfolio/paper-trading/start', { method: 'POST' }),
  stopPaperTrading: () => request<PaperTradingSummary>('/api/portfolio/paper-trading/stop', { method: 'POST' }),
  getLivePositions: () => request<LivePositionCard[]>('/api/portfolio/live-positions'),
  getLedger: (params?: { date?: string; strategy?: string; sector?: string; outcome?: string; symbol?: string }) => {
    const qs = new URLSearchParams();
    if (params?.date) qs.set('date', params.date);
    if (params?.strategy) qs.set('strategy', params.strategy);
    if (params?.sector) qs.set('sector', params.sector);
    if (params?.outcome) qs.set('outcome', params.outcome);
    if (params?.symbol) qs.set('symbol', params.symbol);
    const q = qs.toString();
    return request<TradeLedgerEntry[]>(q ? `/api/portfolio/ledger?${q}` : '/api/portfolio/ledger');
  },
  runMarketClose: () => request<MarketCloseReport>('/api/portfolio/market-close', { method: 'POST' }),
  getMarketCloseReports: () => request<MarketCloseReport[]>('/api/portfolio/market-close-reports'),
  getSupervisedServices: () => request<BackgroundServiceHealth[]>('/api/portfolio/services'),
  getIntelligenceSnapshot: () => request<MarketIntelligenceSnapshot>('/api/intelligence/snapshot'),
  getMarketMemory: (symbol = '') =>
    request<MarketMemoryRecord[]>(symbol ? `/api/intelligence/memory?symbol=${encodeURIComponent(symbol)}` : '/api/intelligence/memory'),
  getDiscoveredPatterns: () => request<DiscoveredPattern[]>('/api/intelligence/patterns'),
  discoverPatterns: () => request<DiscoveredPattern[]>('/api/intelligence/discover', { method: 'POST' }),
  learnBreakoutSymbol: (symbol: string, catalyst = '') =>
    request<{ symbol: string; candlesEvaluated: number; surgesLearnedCount: number; summary: string }>(
      `/api/intelligence/learn/${encodeURIComponent(symbol)}${catalyst ? `?catalyst=${encodeURIComponent(catalyst)}` : ''}`,
      { method: 'POST' },
    ),
  learnDiscoveryUniverse: () =>
    request<{ symbol: string; surgesLearnedCount: number; summary: string }[]>('/api/intelligence/learn-universe', {
      method: 'POST',
    }),
  getDailyWinners: (date = '') =>
    request<DailyWinnersReport>(date ? `/api/intelligence/daily-winners?date=${encodeURIComponent(date)}` : '/api/intelligence/daily-winners'),
  analyzeDailyWinners: () =>
    request<DailyWinnersReport>('/api/intelligence/analyze-daily-winners', { method: 'POST' }),
  searchSimilarPatterns: (symbol: string) =>
    request<SimilarPatternSearchResult>(`/api/intelligence/similar/${encodeURIComponent(symbol)}`),
  getEventBusMetrics: () => request<{ publishedEventsCount: number; dispatchedHandlersCount: number }>('/api/intelligence/event-bus'),
};

export function createTradingHubConnection() {
  const hubUrl = API_BASE ? `${API_BASE}/hubs/events` : '/hubs/events';
  return new signalR.HubConnectionBuilder()
    .withUrl(hubUrl, {
      accessTokenFactory: async () => (await authTokenProvider?.().catch(() => null)) || '',
    })
    .withAutomaticReconnect()
    .configureLogging(signalR.LogLevel.Warning)
    .build();
}
