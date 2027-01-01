import { useEffect, useState } from 'react';
import {
  Activity,
  AlertOctagon,
  Bot,
  Database,
  DollarSign,
  RefreshCw,
  ShieldAlert,
  Sparkles,
  Target,
  TrendingUp,
  XCircle,
} from 'lucide-react';
import { api } from '../services/api';
import type {
  DashboardDto,
  GrowwConnectionStatus,
  LivePositionCard,
  MarketCandle,
  MarketQuoteSnapshot,
  PaperTradingSummary,
  ShoonyaConnectionStatus,
  SystemSettings,
} from '../types/atos';
import { CandlestickChart } from '../components/CandlestickChart';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function DashboardPage({
  dashboard,
  paperSummary,
  livePositions,
  quotes,
  settings,
  shoonyaStatus,
  growwStatus,
  symbols,
  onRefresh,
}: {
  dashboard: DashboardDto | null;
  paperSummary: PaperTradingSummary | null;
  livePositions: LivePositionCard[];
  quotes: MarketQuoteSnapshot[];
  settings?: SystemSettings | null;
  shoonyaStatus?: ShoonyaConnectionStatus | null;
  growwStatus?: GrowwConnectionStatus | null;
  symbols: string[];
  onRefresh: () => void;
}) {
  const [selectedSymbol, setSelectedSymbol] = useState(symbols[0] || '');
  const [candles, setCandles] = useState<MarketCandle[]>([]);
  const [busy, setBusy] = useState(false);
  const [scanningAi, setScanningAi] = useState(false);

  useEffect(() => {
    if (!selectedSymbol && symbols.length > 0) {
      setSelectedSymbol(symbols[0]);
    }
  }, [symbols, selectedSymbol]);

  useEffect(() => {
    if (!selectedSymbol) return;
    api.getCandles(selectedSymbol).then(setCandles).catch(() => {});
  }, [selectedSymbol]);

  if (!dashboard) {
    return <div className="p-6 text-sm text-slate-400">Loading ATOS Kernel Telemetry...</div>;
  }

  const handleKillSwitch = async () => {
    setBusy(true);
    try {
      await api.toggleKillSwitch(!dashboard.killSwitchActive, 'Dashboard Emergency Toggle');
      onRefresh();
    } finally {
      setBusy(false);
    }
  };

  const handleResetKillSwitch = async () => {
    setBusy(true);
    try {
      await api.toggleKillSwitch(false, 'Operator Reset Kill Switch from Dashboard');
      onRefresh();
    } finally {
      setBusy(false);
    }
  };

  const handleClosePosition = async (id: string) => {
    setBusy(true);
    try {
      await api.closePosition(id, 'Operator Exit from Dashboard');
      onRefresh();
    } finally {
      setBusy(false);
    }
  };

  const handleStartStopPaper = async () => {
    setBusy(true);
    try {
      if (paperSummary?.started) {
        await api.stopPaperTrading();
      } else {
        await api.startPaperTrading();
      }
      onRefresh();
    } finally {
      setBusy(false);
    }
  };

  const handleFetchLiveCandles = async () => {
    if (!selectedSymbol) return;
    setBusy(true);
    try {
      await api.refreshDataSources();
      const bars = await api.getCandles(selectedSymbol);
      setCandles(bars);
      onRefresh();
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="space-y-4">
      {/* Top KPI Grid */}
      <div className="grid grid-cols-2 gap-3 lg:grid-cols-5">
        <Card>
          <CardContent className="flex items-center justify-between">
            <div>
              <p className="text-xs text-slate-400">Market Status</p>
              <div className="mt-1 flex items-center gap-2">
                <span className="text-lg font-bold text-slate-100">{dashboard.marketStatus}</span>
                <Badge variant="info">{dashboard.marketRegime}</Badge>
              </div>
              <p className="mt-1 text-xs text-slate-400">Sentiment: {dashboard.marketSentiment}</p>
            </div>
            <Activity className="h-7 w-7 text-sky-400 opacity-80" />
          </CardContent>
        </Card>

        <Card>
          <CardContent className="flex items-center justify-between">
            <div>
              <p className="text-xs text-slate-400">Today&apos;s P&amp;L</p>
              <p className={`mt-1 text-lg font-bold ${dashboard.todaysPnl >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                {dashboard.todaysPnl >= 0 ? '+' : ''}₹{dashboard.todaysPnl.toLocaleString('en-IN')}
              </p>
              <p className="mt-1 text-xs text-slate-400">
                {dashboard.todaysPnlPercent >= 0 ? '+' : ''}
                {dashboard.todaysPnlPercent}% of ₹{dashboard.capital.toLocaleString('en-IN')}
              </p>
            </div>
            <TrendingUp className="h-7 w-7 text-emerald-400 opacity-80" />
          </CardContent>
        </Card>

        <Card>
          <CardContent className="flex items-center justify-between">
            <div>
              <p className="text-xs text-slate-400">Risk Used / Daily Loss Left</p>
              <p className="mt-1 text-lg font-bold text-amber-400">{dashboard.riskUsedPercent}%</p>
              <p className="mt-1 text-xs text-slate-400">
                Loss Budget Left: ₹{dashboard.dailyLossRemainingAmount.toLocaleString('en-IN')} (1% cap)
              </p>
            </div>
            <ShieldAlert className="h-7 w-7 text-amber-400 opacity-80" />
          </CardContent>
        </Card>

        <Card>
          <CardContent className="flex items-center justify-between">
            <div>
              <p className="text-xs text-slate-400">Daily Profit Target (3–4%)</p>
              <p className="mt-1 text-lg font-bold text-sky-400">{dashboard.dailyTargetProgressPercent}%</p>
              <p className="mt-1 text-xs text-slate-400">
                Goal: ₹{dashboard.dailyTargetMinAmount.toLocaleString('en-IN')} – ₹{dashboard.dailyTargetMaxAmount.toLocaleString('en-IN')}
              </p>
            </div>
            <Target className="h-7 w-7 text-sky-400 opacity-80" />
          </CardContent>
        </Card>

        <Card>
          <CardContent className="flex items-center justify-between">
            <div>
              <p className="text-xs text-slate-400">System Health</p>
              <div className="mt-1 flex items-center gap-2 text-sm font-semibold">
                <span className="flex items-center gap-1 text-emerald-400">
                  <Database className="h-3.5 w-3.5" /> {dashboard.connectedApisCount}/{dashboard.totalApisCount} APIs
                </span>
                <span className="flex items-center gap-1 text-sky-400">
                  <Bot className="h-3.5 w-3.5" /> {dashboard.runningAgentsCount}/{dashboard.totalAgentsCount}
                </span>
              </div>
              <p className="mt-1 text-xs text-slate-400">Active Trades: {dashboard.activeTradesCount}</p>
            </div>
            <DollarSign className="h-7 w-7 text-slate-400 opacity-70" />
          </CardContent>
        </Card>
      </div>

      {/* Kill Switch & Halt Banner */}
      {(dashboard.killSwitchActive || dashboard.tradingHalted) && (
        <div className="flex items-center justify-between rounded-xl border border-rose-500/40 bg-rose-500/10 px-4 py-3 text-sm text-rose-300">
          <div className="flex items-center gap-2 font-medium">
            <AlertOctagon className="h-5 w-5 text-rose-400" />
            <span>TRADING HALTED: {dashboard.haltReason || 'Emergency Kill Switch Engaged'}</span>
          </div>
          <Button size="sm" variant="secondary" onClick={handleResetKillSwitch} disabled={busy}>
            Reset Kill Switch
          </Button>
        </div>
      )}

      {/* Autonomous Buy & Sell Engine Bar */}
      {settings && (
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-800 bg-slate-900/60 px-4 py-2.5 text-xs">
          <div className="flex flex-wrap items-center gap-2">
            <Bot className={`h-4 w-4 ${settings.autoTradingEnabled ? 'text-emerald-400' : 'text-amber-400'}`} />
            <span className="font-semibold text-slate-100">Autonomous Buy &amp; Sell Agent:</span>
            <Badge variant={settings.autoTradingEnabled ? 'success' : 'warn'}>
              {settings.autoTradingEnabled ? 'ACTIVE (Scanning & Auto-Trading)' : 'PAUSED'}
            </Badge>
            <Badge variant={settings.paperTradingMode ? 'info' : 'success'}>
              {settings.paperTradingMode ? 'Paper Simulation Mode' : 'Live Broker Execution'}
            </Badge>
            <Badge variant={settings.autoDailyPaperSchedule ? 'info' : 'muted'}>
              {settings.autoDailyPaperSchedule
                ? `Daily Schedule: ${settings.tradingStartIst}–${settings.tradingEndIst} IST`
                : 'Manual Schedule'}
            </Badge>
            <Badge variant={growwStatus?.connected || shoonyaStatus?.connected ? 'success' : 'muted'}>
              {growwStatus?.connected
                ? `Groww ${growwStatus.mode}`
                : shoonyaStatus?.connected
                  ? `Shoonya ${shoonyaStatus.mode}${shoonyaStatus.userId ? ` (${shoonyaStatus.userId})` : ''}`
                  : `${settings.activeBroker} Disconnected`}
            </Badge>
          </div>
          <Button
            size="sm"
            variant={settings.autoTradingEnabled ? 'secondary' : 'primary'}
            disabled={busy}
            onClick={async () => {
              setBusy(true);
              try {
                await api.toggleAutoTrading(!settings.autoTradingEnabled);
                onRefresh();
              } finally {
                setBusy(false);
              }
            }}
          >
            {settings.autoTradingEnabled ? 'Pause Auto-Trading' : 'Enable Auto-Buy & Auto-Sell'}
          </Button>
        </div>
      )}

      {/* Always-Visible Paper Trading Summary Card */}
      {paperSummary && (
        <Card>
          <CardHeader className="flex flex-wrap items-center justify-between gap-2 py-2.5">
            <div className="flex items-center gap-2">
              <span className="text-xs font-bold uppercase tracking-wider text-sky-400">
                Paper Trading Summary
              </span>
              <Badge variant={paperSummary.started ? 'info' : 'muted'}>
                {paperSummary.started
                  ? `Duration: Day ${paperSummary.durationDays} / ${paperSummary.evaluationPeriodDays}`
                  : 'Not Started'}
              </Badge>
            </div>
            <div className="flex items-center gap-2">
              <Badge
                variant={
                  paperSummary.status === 'READY FOR LIVE TRADING'
                    ? 'success'
                    : paperSummary.status === 'FAIL'
                      ? 'danger'
                      : paperSummary.started
                        ? 'info'
                        : 'muted'
                }
              >
                Status: {paperSummary.status}
              </Badge>
              <Button
                size="sm"
                variant={paperSummary.started ? 'secondary' : 'primary'}
                onClick={handleStartStopPaper}
                disabled={busy}
              >
                {paperSummary.started ? 'Stop Paper Trading' : 'Start Paper Trading'}
              </Button>
            </div>
          </CardHeader>
          <CardContent className="grid grid-cols-2 gap-3 py-3 text-xs sm:grid-cols-5 lg:grid-cols-9">
            <div>
              <div className="text-[11px] text-slate-400">Initial Capital</div>
              <div className="font-mono font-semibold text-slate-200">
                ₹{paperSummary.initialCapital.toLocaleString('en-IN')}
              </div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Current Capital</div>
              <div className="font-mono font-semibold text-sky-400">
                ₹{paperSummary.currentCapital.toLocaleString('en-IN')}
              </div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Trades Executed</div>
              <div className="font-mono font-semibold text-slate-200">{paperSummary.totalTrades}</div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Total Profit</div>
              <div className="font-mono font-semibold text-emerald-400">
                ₹{paperSummary.totalProfit.toLocaleString('en-IN')}
              </div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Total Loss</div>
              <div className="font-mono font-semibold text-rose-400">
                ₹{paperSummary.totalLoss.toLocaleString('en-IN')}
              </div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Win Rate</div>
              <div className="font-mono font-semibold text-emerald-400">
                {paperSummary.winRatePercent === null ? 'N/A' : `${paperSummary.winRatePercent}%`}
              </div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Max Drawdown</div>
              <div className="font-mono font-semibold text-amber-400">{paperSummary.maxDrawdownPercent}%</div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Portfolio</div>
              <div className="font-mono text-slate-200">
                {paperSummary.openPositionsCount === 0 ? 'Empty' : `${paperSummary.openPositionsCount} Open`}
              </div>
            </div>
            <div>
              <div className="text-[11px] text-slate-400">Return</div>
              <div className={`font-mono font-bold ${paperSummary.returnPercent >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                {paperSummary.returnPercent >= 0 ? '+' : ''}{paperSummary.returnPercent}%
              </div>
            </div>
          </CardContent>
        </Card>
      )}

      {/* Main Chart + Live Position Cards */}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <Card className="xl:col-span-2">
          <CardHeader className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <span className="text-sm font-semibold text-slate-100">Market Price &amp; Structure</span>
              <select
                value={selectedSymbol}
                onChange={(e) => setSelectedSymbol(e.target.value)}
                className="rounded-md border border-slate-700 bg-slate-900 px-2 py-1 text-xs text-slate-200"
              >
                {symbols.map((sym) => (
                  <option key={sym} value={sym}>
                    {sym}
                  </option>
                ))}
              </select>
            </div>
            <div className="flex items-center gap-2">
              <Button size="sm" variant="secondary" onClick={handleFetchLiveCandles} disabled={busy || !selectedSymbol}>
                Fetch Live Data
              </Button>
              <Button
                size="sm"
                variant={dashboard.killSwitchActive ? 'secondary' : 'danger'}
                onClick={handleKillSwitch}
                disabled={busy}
              >
                <AlertOctagon className="h-3.5 w-3.5" />
                {dashboard.killSwitchActive ? 'Deactivate Kill Switch' : 'Emergency Kill Switch'}
              </Button>
            </div>
          </CardHeader>
          <CardContent>
            <CandlestickChart candles={candles} symbol={selectedSymbol} height={330} />
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="flex items-center justify-between">
            <span className="text-sm font-semibold text-slate-100">
              Live Position Cards ({livePositions.length > 0 ? livePositions.length : dashboard.openPositions.length})
            </span>
            <Badge variant={dashboard.openPositions.length > 0 ? 'info' : 'muted'}>Real-Time Monitor</Badge>
          </CardHeader>
          <CardContent className="space-y-3">
            {livePositions.length === 0 && dashboard.openPositions.length === 0 ? (
              <div className="rounded-lg border border-dashed border-slate-800 p-6 text-center text-xs text-slate-400">
                Portfolio: Empty — Waiting for Shoonya connection or approved live/paper signal.
              </div>
            ) : (
              (livePositions.length > 0
                ? livePositions
                : dashboard.openPositions.map((p) => ({
                    id: p.id,
                    symbol: p.symbol,
                    sector: 'Equity',
                    side: p.side,
                    quantity: p.quantity,
                    entryPrice: p.averageEntryPrice,
                    currentPrice: p.currentPrice,
                    unrealizedPnl: p.unrealizedPnl,
                    returnPercent: p.averageEntryPrice > 0
                      ? Number((((p.side.toUpperCase() === 'SELL' ? (p.averageEntryPrice - p.currentPrice) : (p.currentPrice - p.averageEntryPrice)) / p.averageEntryPrice) * 100).toFixed(2))
                      : 0,
                    stopLoss: p.stopLoss,
                    targetPrice: p.targetPrice,
                    trailingStop: p.trailingStop,
                    aiConfidence: 75,
                    timeSinceEntryMinutes: 0,
                    newsSentiment: 'Neutral',
                    buyerSellerPressure: 'Balanced',
                    imbalancePercent: 0,
                  }))
              ).map((pos) => (
                <div key={pos.id} className="rounded-lg border border-slate-800 bg-slate-900/60 p-3 text-xs space-y-2">
                  <div className="flex items-center justify-between">
                    <div className="flex items-center gap-1.5">
                      <span className="font-bold text-slate-100">{pos.symbol}</span>
                      <Badge variant="muted">{pos.sector}</Badge>
                      <Badge variant={pos.side.toUpperCase() === 'BUY' ? 'success' : 'danger'}>
                        {pos.side.toUpperCase() === 'SELL' ? 'SHORT SELL' : pos.side.toUpperCase()}
                      </Badge>
                    </div>
                    <span className={`font-mono font-bold ${pos.unrealizedPnl >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                      {pos.unrealizedPnl >= 0 ? '+' : ''}₹{pos.unrealizedPnl.toFixed(2)} ({pos.returnPercent >= 0 ? '+' : ''}{pos.returnPercent}%)
                    </span>
                  </div>

                  <div className="grid grid-cols-3 gap-1.5 text-[11px] text-slate-300">
                    <div>Qty: <span className="font-mono">{pos.quantity}</span></div>
                    <div>Entry: <span className="font-mono">₹{pos.entryPrice.toFixed(2)}</span></div>
                    <div>LTP: <span className="font-mono">₹{pos.currentPrice.toFixed(2)}</span></div>
                    <div>SL: <span className="font-mono text-rose-300">₹{pos.stopLoss.toFixed(2)}</span></div>
                    <div>Trail: <span className="font-mono text-amber-300">₹{pos.trailingStop.toFixed(2)}</span></div>
                    <div>Target: <span className="font-mono text-emerald-300">₹{pos.targetPrice.toFixed(2)}</span></div>
                  </div>

                  <div className="flex flex-wrap items-center gap-2 text-[11px] text-slate-400">
                    <span>AI Conf: <strong className="text-sky-400">{pos.aiConfidence}%</strong></span>
                    <span>Age: <strong>{pos.timeSinceEntryMinutes}m</strong></span>
                    <span>News: <strong>{pos.newsSentiment}</strong></span>
                    <span>Flow: <strong>{pos.buyerSellerPressure} ({pos.imbalancePercent >= 0 ? '+' : ''}{pos.imbalancePercent}%)</strong></span>
                  </div>

                  <div className="flex justify-end border-t border-slate-800 pt-2">
                    <Button size="sm" variant="danger" onClick={() => handleClosePosition(pos.id)} disabled={busy}>
                      <XCircle className="h-3 w-3" /> Exit Position
                    </Button>
                  </div>
                </div>
              ))
            )}
          </CardContent>
        </Card>
      </div>

      {/* AI Buy / Sell Price Signals */}
      <Card>
        <CardHeader className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <Sparkles className="h-4 w-4 text-sky-400" />
            <div>
              <span className="text-sm font-semibold text-slate-100">
                AI Agent Buy / Stop-Loss / Sell Target Prices
              </span>
              <p className="text-xs text-slate-400">
                Live NSE prices analyzed by multi-agent quant models — execute safe paper trades before broker live API activates
              </p>
            </div>
          </div>
          <Button
            size="sm"
            variant="secondary"
            disabled={scanningAi}
            onClick={async () => {
              setScanningAi(true);
              try {
                await api.analyzeAllSymbols(Boolean(settings?.autoTradingEnabled));
                onRefresh();
              } finally {
                setScanningAi(false);
              }
            }}
          >
            <RefreshCw className={`h-3.5 w-3.5 ${scanningAi ? 'animate-spin' : ''}`} />
            {scanningAi ? 'Analyzing Live NSE...' : 'Scan Live NSE & Compute AI Prices'}
          </Button>
        </CardHeader>
        <CardContent className="overflow-x-auto">
          {quotes.filter((q) => q.suggestedEntry > 0).length === 0 ? (
            <div className="rounded-lg border border-dashed border-slate-800 p-5 text-center text-xs text-slate-400">
              No AI price levels computed yet — click &quot;Scan Live NSE &amp; Compute AI Prices&quot; above to pull live NSE quotes and generate AI Entry (Buy), Stop-Loss, and Target (Sell) prices.
            </div>
          ) : (
            <table className="w-full text-left text-xs">
              <thead className="border-b border-slate-800 text-slate-400">
                <tr>
                  <th className="py-2 pr-3">Symbol</th>
                  <th className="py-2 pr-3">Live LTP</th>
                  <th className="py-2 pr-3">AI Buy / Entry</th>
                  <th className="py-2 pr-3">Stop Loss</th>
                  <th className="py-2 pr-3">AI Sell / Target</th>
                  <th className="py-2 pr-3">Qty</th>
                  <th className="py-2 pr-3">Decision</th>
                  <th className="py-2 pr-3">Confidence</th>
                  <th className="py-2 text-right">Paper Execution</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-800/60">
                {quotes
                  .filter((q) => q.suggestedEntry > 0)
                  .slice(0, 10)
                  .map((q) => (
                    <tr key={q.symbol} className="hover:bg-slate-900/50">
                      <td className="py-2 pr-3 font-bold text-slate-100">{q.symbol}</td>
                      <td className="py-2 pr-3 font-mono text-slate-200">₹{q.ltp.toFixed(2)}</td>
                      <td className="py-2 pr-3 font-mono font-semibold text-sky-300">₹{q.suggestedEntry.toFixed(2)}</td>
                      <td className="py-2 pr-3 font-mono text-rose-400">₹{q.suggestedStopLoss.toFixed(2)}</td>
                      <td className="py-2 pr-3 font-mono font-semibold text-emerald-400">₹{q.suggestedTarget.toFixed(2)}</td>
                      <td className="py-2 pr-3 font-mono text-slate-300">{q.suggestedQuantity}</td>
                      <td className="py-2 pr-3">
                        <Badge
                          variant={
                            q.latestDecision === 'BUY'
                              ? 'success'
                              : q.latestDecision === 'SELL'
                                ? 'danger'
                                : 'warn'
                          }
                        >
                          {q.latestDecision}
                        </Badge>
                      </td>
                      <td className="py-2 pr-3 font-mono text-slate-300">{q.latestConfidence.toFixed(1)}%</td>
                      <td className="py-2 text-right">
                        <Button
                          size="sm"
                          disabled={busy || scanningAi}
                          onClick={async () => {
                            setBusy(true);
                            try {
                              await api.analyzeSymbol(q.symbol, true);
                              onRefresh();
                            } finally {
                              setBusy(false);
                            }
                          }}
                        >
                          Paper Trade
                        </Button>
                      </td>
                    </tr>
                  ))}
              </tbody>
            </table>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
