import { useEffect, useState } from 'react';
import { History, Pause, Play, RotateCcw, SkipForward } from 'lucide-react';
import { api } from '../services/api';
import type { SystemEvent, TimeTravelSession } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from './ui/primitives';

export function TimeTravelModal({
  open,
  onClose,
}: {
  open: boolean;
  onClose: () => void;
}) {
  const [session, setSession] = useState<TimeTravelSession | null>(null);
  const [cursor, setCursor] = useState(0);
  const [playing, setPlaying] = useState(false);

  useEffect(() => {
    if (!open) return;
    api.getTimeTravel().then((res) => {
      setSession(res);
      setCursor(res.events.length > 0 ? res.events.length - 1 : 0);
    });
  }, [open]);

  useEffect(() => {
    if (!playing || !session) return;
    if (cursor >= session.events.length - 1) {
      setPlaying(false);
      return;
    }
    const timer = setTimeout(() => setCursor((c) => c + 1), 900);
    return () => clearTimeout(timer);
  }, [playing, cursor, session]);

  if (!open) return null;

  const events: SystemEvent[] = session?.events ?? [];
  const visibleEvents = events.slice(0, cursor + 1);
  const currentEvent = events[cursor];

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4 backdrop-blur-sm">
      <Card className="flex max-h-[88vh] w-full max-w-4xl flex-col">
        <CardHeader className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <History className="h-5 w-5 text-sky-400" />
            <div>
              <h2 className="text-base font-bold text-slate-100">Time Travel — Session Replay</h2>
              <p className="text-xs text-slate-400">Replay any trading day second-by-second with full decision transparency</p>
            </div>
          </div>
          <div className="flex items-center gap-2">
            <select
              className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-xs text-slate-200"
              value={session?.tradingDate ?? ''}
              onChange={(e) => {
                setPlaying(false);
                api.getTimeTravel(e.target.value).then((res) => {
                  setSession(res);
                  setCursor(0);
                });
              }}
            >
              {(session?.availableDates ?? []).map((d) => (
                <option key={d} value={d}>
                  {d}
                </option>
              ))}
            </select>
            <Button size="sm" variant="secondary" onClick={onClose}>
              Close
            </Button>
          </div>
        </CardHeader>

        <CardContent className="flex flex-1 flex-col gap-4 overflow-hidden">
          <div className="flex flex-wrap items-center gap-3 rounded-lg border border-slate-800 bg-slate-900/70 p-3">
            <Button
              size="sm"
              onClick={() => {
                if (cursor >= events.length - 1) setCursor(0);
                setPlaying(!playing);
              }}
              disabled={events.length === 0}
            >
              {playing ? <Pause className="h-3.5 w-3.5" /> : <Play className="h-3.5 w-3.5" />}
              {playing ? 'Pause' : 'Replay Day'}
            </Button>
            <Button
              size="sm"
              variant="secondary"
              onClick={() => {
                setPlaying(false);
                setCursor(0);
              }}
              disabled={events.length === 0}
            >
              <RotateCcw className="h-3.5 w-3.5" /> 09:15 Start
            </Button>
            <Button
              size="sm"
              variant="secondary"
              onClick={() => setCursor((c) => Math.min(events.length - 1, c + 1))}
              disabled={cursor >= events.length - 1}
            >
              <SkipForward className="h-3.5 w-3.5" /> Step
            </Button>

            <input
              type="range"
              min={0}
              max={Math.max(0, events.length - 1)}
              value={cursor}
              onChange={(e) => {
                setPlaying(false);
                setCursor(Number(e.target.value));
              }}
              className="flex-1 accent-sky-400"
            />
            <span className="font-mono text-xs text-sky-400">
              {currentEvent ? `${currentEvent.istTimeDisplay} IST` : '--:--:--'} ({cursor + 1}/{events.length})
            </span>
          </div>

          <div className="flex-1 space-y-2 overflow-y-auto pr-1">
            {visibleEvents.map((ev, idx) => (
              <div
                key={ev.id}
                className={`flex items-start gap-3 rounded-lg border p-2.5 text-xs ${
                  idx === cursor
                    ? 'border-sky-500/60 bg-sky-500/10'
                    : 'border-slate-800/80 bg-slate-900/50'
                }`}
              >
                <span className="font-mono text-slate-400">{ev.istTimeDisplay}</span>
                <Badge
                  variant={
                    ev.severity === 'Success'
                      ? 'success'
                      : ev.severity === 'Warning'
                        ? 'warn'
                        : ev.severity === 'Critical' || ev.severity === 'Error'
                          ? 'danger'
                          : 'info'
                  }
                >
                  {ev.category}
                </Badge>
                {ev.symbol && <Badge variant="default">{ev.symbol}</Badge>}
                <div className="flex-1">
                  <div className="font-semibold text-slate-200">{ev.title}</div>
                  <div className="text-slate-400">{ev.message}</div>
                </div>
              </div>
            ))}
          </div>
        </CardContent>
      </Card>
    </div>
  );
}
