import { useState } from 'react';
import { Play, Radar, RefreshCw, Sparkles } from 'lucide-react';
import { api } from '../services/api';
import type { MarketQuoteSnapshot } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function ScannerPage({
  quotes,
  onAnalyzed,
}: {
  quotes: MarketQuoteSnapshot[];
  onAnalyzed: () => void;
}) {
  const [analyzing, setAnalyzing] = useState<string | null>(null);
  const [batchBusy, setBatchBusy] = useState(false);
  const [statusMsg, setStatusMsg] = useState('');

  const handleAnalyze = async (symbol: string, execute: boolean) => {
    setAnalyzing(symbol);
    setStatusMsg('');
    try {
      const d = await api.analyzeSymbol(symbol, execute);
      setStatusMsg(
        d.decision === 'NoTrade'
          ? `${symbol}: AI returned NO TRADE (${d.humanExplanation || d.riskRejectionReason || 'Capital preservation filter'})`
          : `${symbol}: AI ${d.decision.toUpperCase()} Entry ₹${d.suggestedEntry.toFixed(2)} | SL ₹${d.suggestedStopLoss.toFixed(2)} | Target ₹${d.suggestedTarget.toFixed(2)} (${d.aiConfidenceScore.toFixed(1)}% conf)`,
      );
      onAnalyzed();
    } finally {
      setAnalyzing(null);
    }
  };

  const handleAnalyzeAll = async (execute: boolean) => {
    setBatchBusy(true);
    setStatusMsg('');
    try {
      const res = await api.analyzeAllSymbols(execute);
      setStatusMsg(
        `Scanned ${res.analyzedCount} live NSE symbols and computed AI Buy/Stop-Loss/Sell Target levels${execute ? ' (paper orders evaluated)' : ''}.`,
      );
      onAnalyzed();
    } catch (err) {
      setStatusMsg(err instanceof Error ? err.message : 'Failed to scan live NSE symbols.');
    } finally {
      setBatchBusy(false);
    }
  };

  return (
    <Card>
      <CardHeader className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex items-center gap-2">
          <Radar className="h-5 w-5 text-sky-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">
              NSE Market Scanner &amp; AI Price Engine ({quotes.length} Tracked Equities)
            </h2>
            <p className="text-xs text-slate-400">
              Live NSE prices paired with AI-computed Entry (Buy) Price, Stop-Loss, Sell Target &amp; Quantity
            </p>
          </div>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button size="sm" variant="secondary" disabled={batchBusy} onClick={() => handleAnalyzeAll(false)}>
            <RefreshCw className={`h-3.5 w-3.5 ${batchBusy ? 'animate-spin' : ''}`} />
            {batchBusy ? 'Scanning Live NSE...' : 'Fetch Live NSE & Generate AI Prices'}
          </Button>
          <Button size="sm" disabled={batchBusy} onClick={() => handleAnalyzeAll(true)}>
            <Play className="h-3.5 w-3.5" />
            Paper Trade Approved Signals
          </Button>
        </div>
      </CardHeader>
      <CardContent className="space-y-3 overflow-x-auto">
        {statusMsg && (
          <div className="rounded-lg border border-sky-500/30 bg-sky-500/10 px-3 py-2 text-xs text-sky-300">
            {statusMsg}
          </div>
        )}
        {quotes.length === 0 ? (
          <div className="rounded-lg border border-dashed border-slate-800 p-6 text-center text-xs text-slate-400">
            Waiting for Live NSE Data — click &quot;Fetch Live NSE &amp; Generate AI Prices&quot; above or wait for Market Data Service cycle.
          </div>
        ) : (
        <table className="w-full text-left text-xs">
          <thead className="border-b border-slate-800 text-slate-400">
            <tr>
              <th className="py-2.5 pr-3">Symbol</th>
              <th className="py-2.5 pr-3">Live LTP (₹)</th>
              <th className="py-2.5 pr-3">AI Entry / Buy (₹)</th>
              <th className="py-2.5 pr-3">Stop Loss (₹)</th>
              <th className="py-2.5 pr-3">AI Target / Sell (₹)</th>
              <th className="py-2.5 pr-3">Qty</th>
              <th className="py-2.5 pr-3">Change %</th>
              <th className="py-2.5 pr-3">Decision</th>
              <th className="py-2.5 pr-3">Conf</th>
              <th className="py-2.5 text-right">Actions</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800/60">
            {quotes.map((q) => (
              <tr key={q.symbol} className="hover:bg-slate-900/50">
                <td className="py-2.5 pr-3 font-bold text-slate-100">{q.symbol}</td>
                <td className="py-2.5 pr-3 font-mono text-slate-200">₹{q.ltp.toFixed(2)}</td>
                <td className="py-2.5 pr-3 font-mono font-semibold text-sky-300">
                  {q.suggestedEntry > 0 ? `₹${q.suggestedEntry.toFixed(2)}` : '—'}
                </td>
                <td className="py-2.5 pr-3 font-mono text-rose-400">
                  {q.suggestedStopLoss > 0 ? `₹${q.suggestedStopLoss.toFixed(2)}` : '—'}
                </td>
                <td className="py-2.5 pr-3 font-mono font-semibold text-emerald-400">
                  {q.suggestedTarget > 0 ? `₹${q.suggestedTarget.toFixed(2)}` : '—'}
                </td>
                <td className="py-2.5 pr-3 font-mono text-slate-300">
                  {q.suggestedQuantity > 0 ? q.suggestedQuantity : '—'}
                </td>
                <td className={`py-2.5 pr-3 font-mono ${q.changePercent >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                  {q.changePercent >= 0 ? '+' : ''}
                  {q.changePercent.toFixed(2)}%
                </td>
                <td className="py-2.5 pr-3">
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
                <td className="py-2.5 pr-3 font-mono text-slate-300">{q.latestConfidence.toFixed(1)}%</td>
                <td className="py-2.5 text-right">
                  <div className="flex justify-end gap-1.5">
                    <Button
                      size="sm"
                      variant="secondary"
                      disabled={analyzing === q.symbol || batchBusy}
                      onClick={() => handleAnalyze(q.symbol, false)}
                    >
                      <Sparkles className="h-3 w-3" /> Analyze
                    </Button>
                    <Button
                      size="sm"
                      disabled={analyzing === q.symbol || batchBusy}
                      onClick={() => handleAnalyze(q.symbol, true)}
                    >
                      Paper Trade
                    </Button>
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        )}
      </CardContent>
    </Card>
  );
}
