import { useEffect, useState } from 'react';
import { BookText } from 'lucide-react';
import { api } from '../services/api';
import type { TradeLedgerEntry } from '../types/atos';
import { Badge, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function LedgerPage() {
  const [entries, setEntries] = useState<TradeLedgerEntry[]>([]);
  const [symbol, setSymbol] = useState('');
  const [sector, setSector] = useState('');
  const [strategy, setStrategy] = useState('');
  const [outcome, setOutcome] = useState('');
  const [date, setDate] = useState('');

  useEffect(() => {
    const timer = setTimeout(() => {
      api.getLedger({ symbol, sector, strategy, outcome, date }).then(setEntries).catch(() => {});
    }, 200);
    return () => clearTimeout(timer);
  }, [symbol, sector, strategy, outcome, date]);

  return (
    <Card>
      <CardHeader className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex items-center gap-2">
          <BookText className="h-5 w-5 text-sky-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">Complete Trade Ledger ({entries.length} Trades)</h2>
            <p className="text-xs text-slate-400">Full audit of entry/exit prices, brokerage, taxes, slippage, holding time, AI confidence &amp; rationale</p>
          </div>
        </div>
        <div className="flex flex-wrap gap-2 text-xs">
          <input
            value={symbol}
            onChange={(e) => setSymbol(e.target.value.toUpperCase())}
            placeholder="Symbol"
            className="w-24 rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-slate-200"
          />
          <input
            value={sector}
            onChange={(e) => setSector(e.target.value)}
            placeholder="Sector"
            className="w-28 rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-slate-200"
          />
          <input
            value={strategy}
            onChange={(e) => setStrategy(e.target.value)}
            placeholder="Strategy"
            className="w-32 rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-slate-200"
          />
          <input
            type="date"
            value={date}
            onChange={(e) => setDate(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-slate-200"
          />
          <select
            value={outcome}
            onChange={(e) => setOutcome(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-slate-200"
          >
            <option value="">All Outcomes</option>
            <option value="PROFIT">Profit</option>
            <option value="LOSS">Loss</option>
          </select>
        </div>
      </CardHeader>
      <CardContent className="overflow-x-auto">
        {entries.length === 0 ? (
          <div className="rounded-lg border border-dashed border-slate-800 p-6 text-center text-xs text-slate-400">
            No historical trading data available. No Paper or Live Trades Executed Yet.
          </div>
        ) : (
        <table className="w-full text-left text-xs">
          <thead className="border-b border-slate-800 text-slate-400">
            <tr>
              <th className="py-2 pr-3">Trade ID</th>
              <th className="py-2 pr-3">Stock</th>
              <th className="py-2 pr-3">Sector</th>
              <th className="py-2 pr-3">Qty</th>
              <th className="py-2 pr-3">Entry / Exit</th>
              <th className="py-2 pr-3">Fees + Slippage</th>
              <th className="py-2 pr-3">Net P&amp;L</th>
              <th className="py-2 pr-3">Hold Time</th>
              <th className="py-2 pr-3">Confidence</th>
              <th className="py-2 pr-3">Strategy</th>
              <th className="py-2 pr-3">Sentiment</th>
              <th className="py-2">Exit Reason</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800/60">
            {entries.map((t) => (
              <tr key={t.id} className="hover:bg-slate-900/40">
                <td className="py-2 pr-3 font-mono text-[11px] text-slate-400">
                  {t.tradeCode}
                  {t.isPaperTrade && <span className="ml-1 text-sky-400">(P)</span>}
                </td>
                <td className="py-2 pr-3 font-bold text-slate-100">{t.symbol}</td>
                <td className="py-2 pr-3"><Badge variant="muted">{t.sector}</Badge></td>
                <td className="py-2 pr-3 font-mono">{t.quantity}</td>
                <td className="py-2 pr-3 font-mono">₹{t.entryPrice} &rarr; ₹{t.exitPrice}</td>
                <td className="py-2 pr-3 font-mono text-amber-400">₹{(t.brokerageAndTaxes + t.slippageCost).toFixed(2)}</td>
                <td className={`py-2 pr-3 font-mono font-bold ${t.netPnl >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                  {t.netPnl >= 0 ? '+' : ''}₹{t.netPnl.toFixed(2)} ({t.returnPercent}%)
                </td>
                <td className="py-2 pr-3 font-mono text-slate-400">{t.holdingMinutes}m</td>
                <td className="py-2 pr-3 font-mono text-sky-400">{t.aiConfidence}%</td>
                <td className="py-2 pr-3 text-slate-300">{t.strategyUsed}</td>
                <td className="py-2 pr-3">
                  <Badge variant={t.newsSentiment === 'Positive' ? 'success' : t.newsSentiment === 'Negative' ? 'danger' : 'muted'}>
                    {t.newsSentiment}
                  </Badge>
                </td>
                <td className="py-2 text-slate-300">{t.exitReason}</td>
              </tr>
            ))}
          </tbody>
        </table>
        )}
      </CardContent>
    </Card>
  );
}
