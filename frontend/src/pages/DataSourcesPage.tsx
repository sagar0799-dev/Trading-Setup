import { useState } from 'react';
import { Database, RefreshCw } from 'lucide-react';
import { api } from '../services/api';
import type { DataSourceState } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function DataSourcesPage({
  sources,
  onRefresh,
}: {
  sources: DataSourceState[];
  onRefresh: () => void;
}) {
  const [refreshing, setRefreshing] = useState(false);

  const handleRefresh = async () => {
    setRefreshing(true);
    try {
      await api.refreshDataSources();
      onRefresh();
    } finally {
      setRefreshing(false);
    }
  };

  return (
    <Card>
      <CardHeader className="flex items-center justify-between">
        <div className="flex items-center gap-2">
          <Database className="h-5 w-5 text-sky-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">Connected Data Sources &amp; API Telemetry</h2>
            <p className="text-xs text-slate-400">Shoonya, Yahoo Finance, NSE Bhavcopy, TejHQ, NewsAPI, GNews, Screener</p>
          </div>
        </div>
        <Button size="sm" onClick={handleRefresh} disabled={refreshing}>
          <RefreshCw className={`h-3.5 w-3.5 ${refreshing ? 'animate-spin' : ''}`} /> Refresh Feeds
        </Button>
      </CardHeader>
      <CardContent className="space-y-3">
        {sources.map((s) => {
          let logs: string[] = [];
          try {
            logs = JSON.parse(s.recentLogsJson || '[]');
          } catch {
            logs = [];
          }
          return (
            <div key={s.id} className="rounded-lg border border-slate-800 bg-slate-900/50 p-3.5">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <span className="font-semibold text-slate-100">{s.sourceName}</span>
                  <Badge variant="default">{s.category}</Badge>
                  <Badge
                    variant={
                      s.status === 'Connected' ? 'success' : s.status === 'Degraded' ? 'warn' : 'danger'
                    }
                  >
                    {s.status}
                  </Badge>
                </div>
                <div className="flex items-center gap-4 text-xs text-slate-400">
                  <span>Latency: <strong className="font-mono text-slate-200">{s.latencyMs}ms</strong></span>
                  <span>Rate Limit: <strong className="font-mono text-slate-200">{s.rateLimitRemaining}/{s.rateLimitTotal}</strong></span>
                  <span>Requests Today: <strong className="font-mono text-slate-200">{s.requestsToday}</strong></span>
                  <span>Updated: <strong className="font-mono text-slate-200">{new Date(s.lastUpdateUtc).toLocaleTimeString()}</strong></span>
                </div>
              </div>
              {logs.length > 0 && (
                <div className="mt-2 rounded bg-[#090d16] p-2 font-mono text-[11px] text-slate-300">
                  {logs.map((l, idx) => (
                    <div key={idx}>{l}</div>
                  ))}
                </div>
              )}
              {s.lastError && <div className="mt-1.5 text-xs text-rose-400">Error: {s.lastError}</div>}
            </div>
          );
        })}
      </CardContent>
    </Card>
  );
}
