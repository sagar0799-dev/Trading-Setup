import { useMemo, useState } from 'react';
import { Terminal } from 'lucide-react';
import type { SystemEvent } from '../types/atos';
import { Badge, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function LiveConsolePage({ events }: { events: SystemEvent[] }) {
  const [filterCat, setFilterCat] = useState('ALL');
  const [search, setSearch] = useState('');

  const filtered = useMemo(() => {
    return events.filter((ev) => {
      if (filterCat !== 'ALL' && ev.category.toUpperCase() !== filterCat) return false;
      if (search.trim()) {
        const t = search.toLowerCase();
        return (
          ev.title.toLowerCase().includes(t) ||
          ev.message.toLowerCase().includes(t) ||
          (ev.symbol || '').toLowerCase().includes(t) ||
          ev.source.toLowerCase().includes(t)
        );
      }
      return true;
    });
  }, [events, filterCat, search]);

  return (
    <Card className="flex h-[calc(100vh-11rem)] flex-col">
      <CardHeader className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <Terminal className="h-5 w-5 text-emerald-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">Live Event Console (Zero Hidden Backend Actions)</h2>
            <p className="text-xs text-slate-400">Real-time SignalR stream of all market, agent, MCP, risk, and Shoonya actions</p>
          </div>
        </div>
        <div className="flex items-center gap-2">
          <input
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Filter symbol, message, source..."
            className="rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-slate-200 outline-none focus:border-sky-500"
          />
          <select
            value={filterCat}
            onChange={(e) => setFilterCat(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-200"
          >
            {['ALL', 'MARKET', 'DATASOURCE', 'AGENT', 'INDICATOR', 'NEWS', 'PATTERN', 'DECISION', 'RISK', 'ORDER', 'POSITION', 'LEARNING', 'MCP'].map(
              (c) => (
                <option key={c} value={c}>
                  {c}
                </option>
              )
            )}
          </select>
        </div>
      </CardHeader>
      <CardContent className="flex-1 space-y-1.5 overflow-y-auto bg-[#070b12] font-mono text-xs">
        {filtered.map((ev) => (
          <div key={ev.id} className="flex items-start gap-2.5 rounded border border-slate-800/60 bg-slate-900/40 px-3 py-2">
            <span className="shrink-0 text-slate-500">{ev.istTimeDisplay}</span>
            <Badge
              variant={
                ev.severity === 'Success'
                  ? 'success'
                  : ev.severity === 'Warning'
                    ? 'warn'
                    : ev.severity === 'Error' || ev.severity === 'Critical'
                      ? 'danger'
                      : 'info'
              }
              className="shrink-0"
            >
              {ev.category}
            </Badge>
            <span className="shrink-0 text-sky-400">[{ev.source}]</span>
            {ev.symbol && <span className="shrink-0 font-bold text-amber-300">{ev.symbol}</span>}
            <span className="font-semibold text-slate-200">{ev.title}:</span>
            <span className="text-slate-400">{ev.message}</span>
          </div>
        ))}
      </CardContent>
    </Card>
  );
}
