import { useEffect, useState } from 'react';
import { ArrowRightLeft, MoonStar, PieChart, ShieldCheck } from 'lucide-react';
import { api } from '../services/api';
import type {
  MarketCloseReport,
  PaperTradingSummary,
  PortfolioAllocationPlan,
  RotationRecommendation,
} from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function PortfolioPage() {
  const [plan, setPlan] = useState<PortfolioAllocationPlan | null>(null);
  const [rotations, setRotations] = useState<RotationRecommendation[]>([]);
  const [summary, setSummary] = useState<PaperTradingSummary | null>(null);
  const [reports, setReports] = useState<MarketCloseReport[]>([]);
  const [runningClose, setRunningClose] = useState(false);

  const load = async () => {
    const [p, r, s, rep] = await Promise.all([
      api.getPortfolioAllocation(),
      api.getRotations(),
      api.getPaperSummary(),
      api.getMarketCloseReports(),
    ]);
    setPlan(p);
    setRotations(r);
    setSummary(s);
    setReports(rep);
  };

  useEffect(() => {
    load().catch(() => {});
  }, []);

  const handleMarketClose = async () => {
    setRunningClose(true);
    try {
      await api.runMarketClose();
      await load();
    } finally {
      setRunningClose(false);
    }
  };

  return (
    <div className="space-y-4">
      {/* Paper Trading Evaluation Dashboard */}
      {summary && (
        <Card>
          <CardHeader className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <ShieldCheck className="h-5 w-5 text-sky-400" />
              <div>
                <h2 className="text-sm font-semibold text-slate-100">
                  Paper Trading Evaluation ({summary.durationDays} / {summary.evaluationPeriodDays} Days)
                </h2>
                <p className="text-xs text-slate-400">
                  Simulates brokerage, taxes, and slippage before permitting Live Trading
                </p>
              </div>
            </div>
            <div className="flex items-center gap-2">
              <Badge variant={summary.status === 'READY FOR LIVE TRADING' ? 'success' : summary.status === 'FAIL' ? 'danger' : summary.started ? 'info' : 'muted'}>
                Status: {summary.status}
              </Badge>
              <Button
                size="sm"
                variant={summary.started ? 'secondary' : 'primary'}
                onClick={async () => {
                  if (summary.started) await api.stopPaperTrading();
                  else await api.startPaperTrading();
                  await load();
                }}
              >
                {summary.started ? 'Stop Paper Trading' : 'Start Paper Trading'}
              </Button>
            </div>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="grid grid-cols-2 gap-3 sm:grid-cols-4 lg:grid-cols-8">
              {[
                ['Initial Capital', `₹${summary.initialCapital.toLocaleString('en-IN')}`, 'text-slate-100'],
                ['Current Capital', `₹${summary.currentCapital.toLocaleString('en-IN')}`, 'text-sky-400'],
                ['Total Profit / Loss', `₹${summary.totalProfit.toLocaleString('en-IN')} / ₹${summary.totalLoss.toLocaleString('en-IN')}`, 'text-slate-200'],
                ['Net Profit', `${summary.netProfit >= 0 ? '+' : ''}₹${summary.netProfit.toLocaleString('en-IN')}`, summary.netProfit >= 0 ? 'text-emerald-400' : 'text-rose-400'],
                ['Return %', `${summary.returnPercent >= 0 ? '+' : ''}${summary.returnPercent}%`, summary.returnPercent >= 0 ? 'text-emerald-400' : 'text-rose-400'],
                ['Win / Loss Rate', summary.winRatePercent === null ? 'N/A' : `${summary.winRatePercent}% / ${summary.lossRatePercent}%`, 'text-emerald-400'],
                ['Max Drawdown', `${summary.maxDrawdownPercent}%`, 'text-amber-400'],
                ['Best / Worst', `₹${summary.largestWinner} / ₹${summary.largestLoser}`, 'text-slate-200'],
              ].map(([label, value, cls]) => (
                <div key={label} className="rounded-lg border border-slate-800 bg-[#090d16] p-2.5">
                  <div className="text-[11px] text-slate-400">{label}</div>
                  <div className={`mt-1 font-mono text-sm font-bold ${cls}`}>{value}</div>
                </div>
              ))}
            </div>

            {summary.dailyPerformance.length > 0 && (
              <div>
                <div className="mb-2 text-xs font-semibold text-slate-300">Daily Paper Performance</div>
                <div className="grid grid-cols-2 gap-2 sm:grid-cols-5">
                  {summary.dailyPerformance.map((d) => (
                    <div key={d.date} className="rounded-lg border border-slate-800 bg-slate-900/50 p-2 text-xs">
                      <div className="font-mono text-slate-400">{d.date}</div>
                      <div className={`font-mono font-bold ${d.netPnl >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                        {d.netPnl >= 0 ? '+' : ''}₹{d.netPnl.toLocaleString('en-IN')} ({d.returnPercent}%)
                      </div>
                      <div className="text-[10px] text-slate-500">{d.tradesCount} trades</div>
                    </div>
                  ))}
                </div>
              </div>
            )}
          </CardContent>
        </Card>
      )}

      {/* Multi-Stock Portfolio Allocation Engine */}
      {plan && (
        <Card>
          <CardHeader className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <PieChart className="h-5 w-5 text-sky-400" />
              <div>
                <h2 className="text-sm font-semibold text-slate-100">
                  Portfolio Allocation Engine (Multi-Sector Diversification)
                </h2>
                <p className="text-xs text-slate-400">{plan.rationale}</p>
              </div>
            </div>
            <div className="flex items-center gap-2">
              <Badge variant="success">Diversification: {plan.diversificationScore}/100</Badge>
              <Badge variant="info">
                Cash Reserve: {plan.cashReservePercent}% (₹{plan.cashReserveAmount.toLocaleString('en-IN')})
              </Badge>
            </div>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="flex flex-wrap gap-2">
              {Object.entries(plan.sectorWeights).map(([sec, pct]) => (
                <Badge key={sec} variant="default">
                  {sec}: {pct}%
                </Badge>
              ))}
            </div>

            <div className="overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-slate-800 text-slate-400">
                  <tr>
                    <th className="py-2 pr-4">Symbol</th>
                    <th className="py-2 pr-4">Sector</th>
                    <th className="py-2 pr-4">Weight %</th>
                    <th className="py-2 pr-4">Capital (₹)</th>
                    <th className="py-2 pr-4">Rec. Qty</th>
                    <th className="py-2 pr-4">LTP (₹)</th>
                    <th className="py-2 pr-4">Confidence</th>
                    <th className="py-2 pr-4">Exp. Return</th>
                    <th className="py-2">Max Risk</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-800/60">
                  {plan.allocations.map((a) => (
                    <tr key={a.symbol}>
                      <td className="py-2 pr-4 font-bold text-slate-100">{a.symbol}</td>
                      <td className="py-2 pr-4"><Badge variant="muted">{a.sector}</Badge></td>
                      <td className="py-2 pr-4 font-mono text-sky-400 font-bold">{a.weightPercent}%</td>
                      <td className="py-2 pr-4 font-mono">₹{a.allocatedCapital.toLocaleString('en-IN')}</td>
                      <td className="py-2 pr-4 font-mono">{a.recommendedQuantity}</td>
                      <td className="py-2 pr-4 font-mono">₹{a.currentPrice.toFixed(2)}</td>
                      <td className="py-2 pr-4 font-mono text-emerald-400">{a.confidenceScore}%</td>
                      <td className="py-2 pr-4 font-mono text-emerald-400">+{a.expectedReturnPercent}%</td>
                      <td className="py-2 font-mono text-amber-400">{a.expectedRiskPercent}%</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </CardContent>
        </Card>
      )}

      {/* Intelligent Portfolio Rotation + Market Close Processing */}
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
        <Card>
          <CardHeader className="flex items-center gap-2">
            <ArrowRightLeft className="h-5 w-5 text-sky-400" />
            <h3 className="text-sm font-semibold text-slate-100">Intelligent Portfolio Rotation</h3>
          </CardHeader>
          <CardContent className="space-y-2.5 text-xs">
            {rotations.length === 0 ? (
              <div className="text-slate-400">No active rotations recommended. Current holdings optimal.</div>
            ) : (
              rotations.map((r, i) => (
                <div key={i} className="rounded-lg border border-slate-800 bg-[#090d16] p-3">
                  <div className="flex items-center justify-between">
                    <span className="font-semibold text-slate-100">
                      {r.exitSymbol} ({r.exitConfidence}%) &rarr; {r.enterSymbol} ({r.enterConfidence}%)
                    </span>
                    <Badge variant={r.shouldRotate ? 'success' : 'muted'}>
                      {r.shouldRotate ? 'ROTATE' : 'HOLD'}
                    </Badge>
                  </div>
                  <p className="mt-1 text-slate-400">{r.reason}</p>
                </div>
              ))
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <MoonStar className="h-5 w-5 text-sky-400" />
              <h3 className="text-sm font-semibold text-slate-100">Market Close Processing &amp; Reports</h3>
            </div>
            <Button size="sm" onClick={handleMarketClose} disabled={runningClose}>
              {runningClose ? 'Processing...' : 'Run Market Close'}
            </Button>
          </CardHeader>
          <CardContent className="space-y-2.5 text-xs">
            {reports.length === 0 ? (
              <div className="text-slate-400">Click &quot;Run Market Close&quot; to download final bars, analyze trades, and prepare next-day watchlist.</div>
            ) : (
              reports.slice(0, 3).map((rep) => (
                <div key={rep.id} className="rounded-lg border border-slate-800 bg-[#090d16] p-3 space-y-1">
                  <div className="flex items-center justify-between">
                    <span className="font-bold text-slate-100">Session {rep.tradingDate}</span>
                    <Badge variant={rep.netPnl >= 0 ? 'success' : 'danger'}>
                      Net: ₹{rep.netPnl.toLocaleString('en-IN')}
                    </Badge>
                  </div>
                  <p className="text-slate-300">{rep.summaryReport}</p>
                  <p className="text-sky-300">Retraining: {rep.retrainingInsights}</p>
                  <p className="font-mono text-[11px] text-slate-400">Next Watchlist: {rep.nextSessionWatchlistCsv}</p>
                </div>
              ))
            )}
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
