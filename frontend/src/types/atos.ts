export interface SystemEvent {
  id: string;
  timestampUtc: string;
  tradingDate: string;
  istTimeDisplay: string;
  category: string;
  severity: string;
  source: string;
  symbol?: string | null;
  title: string;
  message: string;
  payloadJson?: string | null;
}

export interface MarketQuoteSnapshot {
  id: string;
  symbol: string;
  exchange: string;
  ltp: number;
  open: number;
  high: number;
  low: number;
  previousClose: number;
  changePercent: number;
  volume: number;
  vwap: number;
  totalBuyQuantity: number;
  totalSellQuantity: number;
  bidAskImbalance: number;
  openInterest: number;
  trend: string;
  latestAiScore: number;
  latestDecision: string;
  latestConfidence: number;
  suggestedEntry: number;
  suggestedStopLoss: number;
  suggestedTarget: number;
  suggestedQuantity: number;
  updatedAtUtc: string;
}

export interface MarketCandle {
  id: string;
  symbol: string;
  timestampUtc: string;
  open: number;
  high: number;
  low: number;
  close: number;
  volume: number;
  deliveryPercent: number;
}

export interface AgentState {
  id: string;
  agentName: string;
  description: string;
  status: 'Running' | 'Idle' | 'Failed';
  lastExecutionUtc?: string;
  durationMs: number;
  dataProcessedCount: number;
  lastMessage: string;
  errorMessage?: string | null;
}

export interface DataSourceState {
  id: string;
  sourceName: string;
  category: string;
  status: 'Connected' | 'Degraded' | 'Disconnected';
  latencyMs: number;
  lastUpdateUtc: string;
  rateLimitRemaining: number;
  rateLimitTotal: number;
  requestsToday: number;
  lastError?: string | null;
  recentLogsJson: string;
}

export interface Position {
  id: string;
  symbol: string;
  side: string;
  quantity: number;
  averageEntryPrice: number;
  currentPrice: number;
  stopLoss: number;
  trailingStop: number;
  targetPrice: number;
  unrealizedPnl: number;
  realizedPnl: number;
  isOpen: boolean;
  openedAtUtc: string;
}

export interface DashboardDto {
  marketStatus: string;
  marketRegime: string;
  todaysPnl: number;
  todaysPnlPercent: number;
  capital: number;
  riskUsedAmount: number;
  riskUsedPercent: number;
  dailyLossRemainingAmount: number;
  dailyTargetMinAmount: number;
  dailyTargetMaxAmount: number;
  dailyTargetProgressPercent: number;
  activeTradesCount: number;
  killSwitchActive: boolean;
  tradingHalted: boolean;
  haltReason?: string | null;
  marketSentiment: string;
  connectedApisCount: number;
  totalApisCount: number;
  runningAgentsCount: number;
  totalAgentsCount: number;
  openPositions: Position[];
  dataSources: DataSourceState[];
  agents: AgentState[];
}

export interface TradeDecision {
  id: string;
  symbol: string;
  timestampUtc: string;
  currentPrice: number;
  technicalScore: number;
  priceActionScore: number;
  volumeScore: number;
  orderFlowScore: number;
  historicalScore: number;
  newsScore: number;
  marketTrendScore: number;
  sectorScore: number;
  volatilityScore: number;
  riskRewardScore: number;
  aiConfidenceScore: number;
  finalScore: number;
  confidenceThreshold: number;
  decision: string;
  marketRegime: string;
  riskApproved: boolean;
  riskRejectionReason?: string | null;
  suggestedEntry: number;
  suggestedStopLoss: number;
  suggestedTarget: number;
  suggestedQuantity: number;
  humanExplanation: string;
  indicatorsSnapshotJson: string;
  patternMatchSummary: string;
  decisionHierarchyJson?: string;
  traderChecklistJson?: string;
  structuredRationaleJson?: string;
}

export interface TradeOrder {
  id: string;
  symbol: string;
  exchange: string;
  direction: string;
  quantity: number;
  orderType: string;
  price: number;
  stopLoss: number;
  targetPrice: number;
  status: 'Pending' | 'Filled' | 'Cancelled' | 'Rejected';
  brokerOrderId: string;
  requestPayloadJson: string;
  responsePayloadJson: string;
  rejectionReason?: string | null;
  isPaperTrade: boolean;
  createdAtUtc: string;
}

export interface TradeLearningRecord {
  id: string;
  symbol: string;
  direction: string;
  entryPrice: number;
  exitPrice: number;
  quantity: number;
  pnl: number;
  pnlPercent: number;
  outcome: string;
  whyTaken: string;
  indicatorsJson: string;
  newsJson: string;
  orderFlowJson: string;
  volumeJson: string;
  marketRegime: string;
  aiReasoning: string;
  lessonsLearned: string;
  recordedAtUtc: string;
}

export interface BacktestResult {
  symbol: string;
  strategy: string;
  totalTrades: number;
  winRate: number;
  maxDrawdownPercent: number;
  netProfit: number;
  sharpeRatio: number;
  profitFactor: number;
  maxLosingStreak: number;
  equityCurve: { date: string; equity: number; drawdownPercent: number }[];
  trades: { date: string; direction: string; entry: number; exit: number; pnl: number; reason: string }[];
}

export interface SystemSettings {
  id?: string;
  totalCapital: number;
  maxDailyLossPercent: number;
  minDailyTargetPercent: number;
  maxDailyTargetPercent: number;
  maxRiskPerTradePercent: number;
  minRiskRewardRatio: number;
  maxSimultaneousTrades: number;
  confidenceThreshold: number;
  killSwitchActive: boolean;
  paperTradingMode: boolean;
  autoTradingEnabled: boolean;
  autoDailyPaperSchedule?: boolean;
  lastAutoPaperSessionDateIst?: string | null;
  tradingStartIst: string;
  tradingEndIst: string;
  activeStrategy: string;
  llmProvider: string;
  llmModel: string;
  activeBroker: string;
  growwAccessToken?: string;
  growwSegment: string;
  shoonyaUserId: string;
  shoonyaPassword?: string;
  shoonyaVendorCode: string;
  shoonyaApiKey: string;
  shoonyaTotpSecret?: string;
  newsApiKey: string;
  gNewsApiKey: string;
  notificationWebhookUrl: string;
  trackedSymbolsCsv: string;
}

export interface ShoonyaConnectionStatus {
  connected: boolean;
  mode: string;
  userId?: string | null;
  lastError?: string | null;
}

export interface GrowwConnectionStatus {
  connected: boolean;
  mode: string;
  segment: string;
  lastError?: string | null;
}

export interface TimeTravelSession {
  tradingDate: string;
  availableDates: string[];
  totalEvents: number;
  events: SystemEvent[];
}

export interface PortfolioAllocationItem {
  symbol: string;
  sector: string;
  weightPercent: number;
  allocatedCapital: number;
  recommendedQuantity: number;
  currentPrice: number;
  confidenceScore: number;
  expectedReturnPercent: number;
  expectedRiskPercent: number;
  correlationGroup: string;
}

export interface PortfolioSellRecommendation {
  symbol: string;
  sector: string;
  reason: string;
  currentConfidence: number;
}

export interface PortfolioAllocationPlan {
  totalCapital: number;
  cashReservePercent: number;
  cashReserveAmount: number;
  allocatedPercent: number;
  diversificationScore: number;
  sectorWeights: Record<string, number>;
  allocations: PortfolioAllocationItem[];
  stocksToSell: PortfolioSellRecommendation[];
  rationale: string;
}

export interface RotationRecommendation {
  shouldRotate: boolean;
  exitSymbol?: string | null;
  exitConfidence: number;
  enterSymbol?: string | null;
  enterConfidence: number;
  confidenceDelta: number;
  estimatedTurnoverCostPercent: number;
  reason: string;
}

export interface PaperTradingSummary {
  started: boolean;
  startedAtUtc?: string | null;
  durationDays: number;
  evaluationPeriodDays: number;
  initialCapital: number;
  currentCapital: number;
  totalProfit: number;
  totalLoss: number;
  netProfit: number;
  returnPercent: number;
  totalTrades: number;
  winningTrades: number;
  losingTrades: number;
  winRatePercent: number | null;
  lossRatePercent: number | null;
  maxDrawdownPercent: number;
  largestWinner: number;
  largestLoser: number;
  openPositionsCount: number;
  closedPositionsCount: number;
  status: string;
  dailyPerformance: { date: string; netPnl: number; returnPercent: number; tradesCount: number }[];
  portfolioAllocation: Record<string, number>;
}

export interface LivePositionCard {
  id: string;
  symbol: string;
  sector: string;
  side: string;
  quantity: number;
  entryPrice: number;
  currentPrice: number;
  unrealizedPnl: number;
  returnPercent: number;
  stopLoss: number;
  targetPrice: number;
  trailingStop: number;
  aiConfidence: number;
  timeSinceEntryMinutes: number;
  newsSentiment: string;
  buyerSellerPressure: string;
  imbalancePercent: number;
}

export interface TradeLedgerEntry {
  id: string;
  tradeCode: string;
  symbol: string;
  sector: string;
  direction: string;
  buyTimeUtc: string;
  sellTimeUtc: string;
  quantity: number;
  entryPrice: number;
  exitPrice: number;
  grossPnl: number;
  brokerageAndTaxes: number;
  slippageCost: number;
  netPnl: number;
  returnPercent: number;
  holdingMinutes: number;
  aiConfidence: number;
  strategyUsed: string;
  newsSentiment: string;
  technicalSignals: string;
  riskScore: number;
  exitReason: string;
  isPaperTrade: boolean;
}

export interface MarketCloseReport {
  id: string;
  tradingDate: string;
  generatedAtUtc: string;
  totalTrades: number;
  winningTrades: number;
  losingTrades: number;
  netPnl: number;
  winRatePercent: number;
  maxDrawdownPercent: number;
  bestPerformingSymbol: string;
  worstPerformingSymbol: string;
  nextSessionWatchlistCsv: string;
  summaryReport: string;
  retrainingInsights: string;
}

export interface BackgroundServiceHealth {
  id: string;
  serviceName: string;
  status: string;
  lastHeartbeatUtc: string;
  restartCount: number;
  cyclesCompleted: number;
  lastCycleDurationMs: number;
  lastStatusMessage: string;
  lastError?: string | null;
}

export interface MoverSummary {
  symbol: string;
  sector: string;
  industry: string;
  price: number;
  changePercent: number;
  volume: number;
  relativeVolume: number;
  categoryTag: string;
}

export interface SectorRotationItem {
  sector: string;
  avgChangePercent: number;
  advancingCount: number;
  decliningCount: number;
  status: string;
}

export interface MarketIntelligenceSnapshot {
  marketBreadth: {
    advancing: number;
    declining: number;
    unchanged: number;
    advanceDeclineRatio: number;
    marketTone: string;
  };
  sectorRotation: SectorRotationItem[];
  topGainers: MoverSummary[];
  topLosers: MoverSummary[];
  gainersOver3Pct: MoverSummary[];
  gainersOver5Pct: MoverSummary[];
  gainersOver7Pct: MoverSummary[];
  gainersOver9Pct: MoverSummary[];
  volumeSpikes: MoverSummary[];
  breakoutsAndHighs: MoverSummary[];
  gapAndCircuitAlerts: MoverSummary[];
}

export interface MarketMemoryRecord {
  id: string;
  timestampUtc: string;
  eventDate: string;
  eventTimeIst: string;
  symbol: string;
  sector: string;
  industry: string;
  moveCategory: string;
  priceMovePercent: number;
  price: number;
  volume: number;
  relativeVolume: number;
  deliveryPercent: number;
  buyerSellerRatio: number;
  newsSummary: string;
  sentiment: string;
  marketRegime: string;
  sectorTrend: string;
  niftyTrend: string;
  historicalSimilarityScore: number;
  rootCauseExplanation: string;
  finalOutcome: string;
}

export interface DiscoveredPattern {
  id: string;
  patternName: string;
  description: string;
  sectorFilter: string;
  triggerCondition: string;
  occurrencesCount: number;
  winRatePercent: number;
  avgReturnPercent: number;
  avgHoldingDays: number;
  confidenceScore: number;
  validated: boolean;
  discoveredAtUtc: string;
}

export interface SimilarPatternSearchResult {
  symbol: string;
  queryCriteria: string;
  foundMatchesCount: number;
  winRatePercent: number;
  avgReturnPercent: number;
  avgHoldingDays: number;
  confidenceScore: number;
  matchingEvents: MarketMemoryRecord[];
}

export interface DailyWinnerRecord {
  id: string;
  tradingDate: string;
  rank: number;
  symbol: string;
  companyName: string;
  sector: string;
  closePrice: number;
  previousClose: number;
  returnPercent: number;
  volume: number;
  relativeVolume: number;
  gapUpPercent: number;
  volumeCompressionRatio: number;
  isRangeBreakout: boolean;
  heldAboveEma20: boolean;
  rsi14: number;
  winningConditionsCsv: string;
  rootCauseAnalysis: string;
  catalystSummary: string;
  nextDayReturnPercent?: number | null;
  analyzedAtUtc: string;
}

export interface WinningConditionStat {
  condition: string;
  occurrences: number;
  sharePercent: number;
  avgWinnerReturnPercent: number;
}

export interface DailyWinnersReport {
  tradingDate: string;
  availableDates: string[];
  winners: DailyWinnerRecord[];
  topConditions: WinningConditionStat[];
  summary: string;
}

export interface MicrosoftAuthConfig {
  enabled: boolean;
  tenantId: string;
  clientId: string;
  authority: string;
  scope: string;
}

export interface AuthenticatedOperator {
  authenticated: boolean;
  authEnabled: boolean;
  name: string;
  email: string;
  objectId: string;
}
