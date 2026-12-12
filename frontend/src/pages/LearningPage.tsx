import { useEffect, useState } from 'react';
import { BookOpen, Search } from 'lucide-react';
import { api } from '../services/api';
import type { TradeLearningRecord } from '../types/atos';
import { Badge, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function LearningPage() {
  const [records, setRecords] = useState<TradeLearningRecord[]>([]);
  const [search, setSearch] = useState('');

  useEffect(() => {
    const timer = setTimeout(() => {
      api.getLearning(search).then(setRecords).catch(() => {});
    }, 200);
    return () => clearTimeout(timer);
  }, [search]);

  return (
    <Card>
      <CardHeader className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <BookOpen className="h-5 w-5 text-sky-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">Historical Learning &amp; Post-Trade Memory</h2>
            <p className="text-xs text-slate-400">Search every trade by symbol, indicator context, low volume, or outcome</p>
          </div>
        </div>
        <div className="relative">
          <Search className="absolute left-2.5 top-2 h-3.5 w-3.5 text-slate-400" />
          <input
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Search symbol, low volume, loss..."
            className="rounded-lg border border-slate-700 bg-slate-900 py-1.5 pl-8 pr-3 text-xs text-slate-200 outline-none focus:border-sky-500"
          />
        </div>
      </CardHeader>
      <CardContent className="space-y-3">
        {records.length === 0 ? (
          <div className="rounded-lg border border-dashed border-slate-800 p-6 text-center text-xs text-slate-400">
            No historical trading data available. Post-trade learning records appear after real trades close.
          </div>
        ) : records.map((r) => (
          <div key={r.id} className="rounded-xl border border-slate-800 bg-slate-900/50 p-4 text-xs">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <span className="text-sm font-bold text-slate-100">{r.symbol}</span>
                <Badge variant="default">{r.direction}</Badge>
                <Badge variant={r.outcome === 'WIN' ? 'success' : r.outcome === 'LOSS' ? 'danger' : 'muted'}>
                  {r.outcome}
                </Badge>
                <Badge variant="info">Regime: {r.marketRegime}</Badge>
              </div>
              <div className={`font-mono text-sm font-bold ${r.pnl >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                {r.pnl >= 0 ? '+' : ''}₹{r.pnl.toFixed(2)} ({r.pnlPercent >= 0 ? '+' : ''}
                {r.pnlPercent.toFixed(2)}%)
              </div>
            </div>
            <div className="mt-2 space-y-1 text-slate-300">
              <p><strong className="text-slate-400">Why Taken:</strong> {r.whyTaken}</p>
              <p><strong className="text-slate-400">AI Reasoning:</strong> {r.aiReasoning}</p>
              <p><strong className="text-sky-400">Lesson Learned:</strong> {r.lessonsLearned}</p>
            </div>
            <div className="mt-2 flex flex-wrap gap-3 font-mono text-[11px] text-slate-400">
              <span>Entry: ₹{r.entryPrice.toFixed(2)}</span>
              <span>Exit: ₹{r.exitPrice.toFixed(2)}</span>
              <span>Qty: {r.quantity}</span>
              <span>Indicators: {r.indicatorsJson}</span>
            </div>
          </div>
        ))}
      </CardContent>
    </Card>
  );
}
