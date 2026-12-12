import { useState } from 'react';
import { Bot, Cpu, Play } from 'lucide-react';
import { api } from '../services/api';
import type { AgentState, BackgroundServiceHealth } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function AgentsPage({
  agents,
  services,
  onRefresh,
}: {
  agents: AgentState[];
  services: BackgroundServiceHealth[];
  onRefresh: () => void;
}) {
  const [runningName, setRunningName] = useState<string | null>(null);

  const handleTrigger = async (name: string) => {
    setRunningName(name);
    try {
      await api.triggerAgent(name);
      onRefresh();
    } finally {
      setRunningName(null);
    }
  };

  return (
    <Card>
      <CardHeader className="flex items-center justify-between">
        <div className="flex items-center gap-2">
          <Bot className="h-5 w-5 text-sky-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">AI Agent Monitor ({agents.length} Independent Agents)</h2>
            <p className="text-xs text-slate-400">Real-time execution telemetry, duration, and processed records</p>
          </div>
        </div>
      </CardHeader>
      <CardContent>
        <div className="grid grid-cols-1 gap-3 md:grid-cols-2">
          {agents.map((a) => (
            <div key={a.id} className="rounded-lg border border-slate-800 bg-slate-900/50 p-3.5">
              <div className="flex items-start justify-between gap-2">
                <div>
                  <div className="flex items-center gap-2">
                    <span className="font-semibold text-slate-100">{a.agentName}</span>
                    <Badge
                      variant={
                        a.status === 'Running' ? 'success' : a.status === 'Failed' ? 'danger' : 'muted'
                      }
                    >
                      {a.status}
                    </Badge>
                  </div>
                  <p className="mt-1 text-xs text-slate-400">{a.description}</p>
                </div>
                <Button
                  size="sm"
                  variant="secondary"
                  disabled={runningName === a.agentName}
                  onClick={() => handleTrigger(a.agentName)}
                >
                  <Play className="h-3 w-3" /> Run
                </Button>
              </div>
              <div className="mt-3 grid grid-cols-3 gap-2 border-t border-slate-800/80 pt-2 text-[11px] text-slate-400">
                <div>Duration: <span className="font-mono text-slate-200">{a.durationMs}ms</span></div>
                <div>Processed: <span className="font-mono text-slate-200">{a.dataProcessedCount.toLocaleString()}</span></div>
                <div>Last: <span className="font-mono text-slate-200">{a.lastExecutionUtc ? new Date(a.lastExecutionUtc).toLocaleTimeString() : 'N/A'}</span></div>
              </div>
              <div className="mt-2 text-xs text-sky-300/90">{a.lastMessage}</div>
              {a.errorMessage && <div className="mt-1 text-xs text-rose-400">Error: {a.errorMessage}</div>}
            </div>
          ))}
        </div>
      </CardContent>

      {services.length > 0 && (
        <>
          <CardHeader className="border-t border-slate-800/80 flex items-center gap-2">
            <Cpu className="h-5 w-5 text-emerald-400" />
            <div>
              <h3 className="text-sm font-semibold text-slate-100">
                Supervised Continuous Background Services ({services.length} Auto-Restarting Workers)
              </h3>
              <p className="text-xs text-slate-400">Independent heartbeats, cycle timings, and automatic failure recovery</p>
            </div>
          </CardHeader>
          <CardContent>
            <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2 lg:grid-cols-5">
              {services.map((s) => (
                <div key={s.id} className="rounded-lg border border-slate-800 bg-[#090d16] p-3 text-xs">
                  <div className="flex items-center justify-between gap-1">
                    <span className="font-semibold text-slate-100 truncate">{s.serviceName}</span>
                    <Badge variant={s.status === 'Running' ? 'success' : s.status === 'Restarting' ? 'warn' : 'danger'}>
                      {s.status}
                    </Badge>
                  </div>
                  <div className="mt-1.5 text-[11px] text-slate-400">
                    Cycles: <span className="font-mono text-slate-200">{s.cyclesCompleted}</span> • Restarts:{' '}
                    <span className="font-mono text-slate-200">{s.restartCount}</span>
                  </div>
                  <div className="mt-0.5 text-[11px] text-slate-500">{s.lastStatusMessage}</div>
                </div>
              ))}
            </div>
          </CardContent>
        </>
      )}
    </Card>
  );
}
