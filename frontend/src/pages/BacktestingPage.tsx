import { useEffect, useState } from 'react';
import { LineChart, PlayCircle } from 'lucide-react';
import { api } from '../services/api';
import type { BacktestResult, SystemSettings } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function BacktestingPage({
  symbols,
  settings,
}: {
  symbols: string[];
  settings: SystemSettings | null;
}) {
  const [symbol, setSymbol] = useState(symbols[0] || '');
  const [strategy, setStrategy] = useState(settings?.activeStrategy || 'AdaptiveMultiFactor');
  const [lookbackDays, setLookbackDays] = useState(15);
  const [capital, setCapital] = useState(settings?.totalCapital || 0);
  const [confidenceThreshold, setConfidenceThreshold] = useState(settings?.confidenceThreshold || 72);
  const [result, setResult] = useState<BacktestResult | null>(null);
  const [running, setRunning] = useState(false);

  useEffect(() => {
    if (!symbol && symbols.length > 0) setSymbol(symbols[0]);
  }, [symbols, symbol]);

  useEffect(() => {
    if (settings) {
      setCapital(settings.totalCapital);
      setConfidenceThreshold(settings.confidenceThreshold);
      setStrategy(settings.activeStrategy);
    }
  }, [settings]);

  const handleRun = async () => {
    if (!symbol) return;
    setRunning(true);
    try {
      const res = await api.runBacktest({
        symbol,
        strategy,
        lookbackDays,
        initialCapital: capital,
        confidenceThreshold,
      });
      setResult(res);
    } finally {
      setRunning(false);
    }
  };

  return (
    <div className="space-y-4">
      <Card>
        <CardHeader className="flex items-center gap-2">
          <LineChart className="h-5 w-5 text-sky-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">Strategy Backtesting Engine</h2>
            <p className="text-xs text-slate-400">Evaluate win rate, drawdown, Sharpe ratio, profit factor &amp; losing streaks</p>
          </div>
        </CardHeader>
        <CardContent className="grid grid-cols-2 gap-3 sm:grid-cols-5">
          <div>
            <label className="text-[11px] text-slate-400">Symbol</label>
            <select
              value={symbol}
              onChange={(e) => setSymbol(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
            >
              {symbols.map((s) => (
                <option key={s} value={s}>{s}</option>
              ))}
            </select>
          </div>
          <div>
            <label className="text-[11px] text-slate-400">Strategy</label>
            <select
              value={strategy}
              onChange={(e) => setStrategy(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
            >
              <option value="AdaptiveMultiFactor">AdaptiveMultiFactor</option>
              <option value="LongOnlyMomentum">LongOnlyMomentum</option>
              <option value="VwapBreakout">VwapBreakout</option>
            </select>
          </div>
          <div>
            <label className="text-[11px] text-slate-400">Lookback Days</label>
            <input
              type="number"
              value={lookbackDays}
              onChange={(e) => setLookbackDays(Number(e.target.value))}
              className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
            />
          </div>
          <div>
            <label className="text-[11px] text-slate-400">Initial Capital (₹)</label>
            <input
              type="number"
              value={capital}
              onChange={(e) => setCapital(Number(e.target.value))}
              className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
            />
          </div>
          <div className="flex items-end">
            <Button onClick={handleRun} disabled={running} className="w-full">
              <PlayCircle className="h-4 w-4" /> {running ? 'Running...' : 'Run Backtest'}
            </Button>
          </div>
        </CardContent>
      </Card>

      {result && (
        <div className="space-y-4">
          <div className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
            {[
              ['Win Rate', `${result.winRate}%`, 'text-emerald-400'],
              ['Net Profit', `₹${result.netProfit.toLocaleString('en-IN')}`, result.netProfit >= 0 ? 'text-emerald-400' : 'text-rose-400'],
              ['Max Drawdown', `${result.maxDrawdownPercent}%`, 'text-amber-400'],
              ['Sharpe Ratio', `${result.sharpeRatio}`, 'text-sky-400'],
              ['Profit Factor', `${result.profitFactor}`, 'text-sky-400'],
              ['Max Losing Streak', `${result.maxLosingStreak}`, 'text-rose-400'],
            ].map(([k, v, cls]) => (
              <Card key={k}>
                <CardContent>
                  <div className="text-xs text-slate-400">{k}</div>
                  <div className={`mt-1 font-mono text-lg font-bold ${cls}`}>{v}</div>
                </CardContent>
              </Card>
            ))}
          </div>

          <Card>
            <CardHeader>
              <h3 className="text-sm font-semibold text-slate-100">Simulated Trade Log ({result.totalTrades} trades)</h3>
            </CardHeader>
            <CardContent className="max-h-72 overflow-y-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-slate-800 text-slate-400">
                  <tr>
                    <th className="py-2">Time</th>
                    <th className="py-2">Side</th>
                    <th className="py-2">Entry</th>
                    <th className="py-2">Exit</th>
                    <th className="py-2">P&amp;L</th>
                    <th className="py-2">Reason</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-800/60">
                  {result.trades.map((t, idx) => (
                    <tr key={idx}>
                      <td className="py-1.5 font-mono text-slate-400">{t.date}</td>
                      <td className="py-1.5">
                        <Badge variant={t.direction === 'BUY' ? 'success' : 'danger'}>{t.direction}</Badge>
                      </td>
                      <td className="py-1.5 font-mono">₹{t.entry}</td>
                      <td className="py-1.5 font-mono">₹{t.exit}</td>
                      <td className={`py-1.5 font-mono font-bold ${t.pnl >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                        {t.pnl >= 0 ? '+' : ''}₹{t.pnl}
                      </td>
                      <td className="py-1.5 text-slate-400">{t.reason}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </CardContent>
          </Card>
        </div>
      )}
    </div>
  );
}
