import { useState } from 'react';
import { FileSpreadsheet, Send } from 'lucide-react';
import { api } from '../services/api';
import type { TradeOrder } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function OrdersPage({
  orders,
  onRefresh,
}: {
  orders: TradeOrder[];
  onRefresh: () => void;
}) {
  const [tab, setTab] = useState<'ALL' | 'Pending' | 'Filled' | 'Cancelled' | 'Rejected'>('ALL');
  const [symbol, setSymbol] = useState('RELIANCE');
  const [direction, setDirection] = useState(1);
  const [entryPrice, setEntryPrice] = useState(1295);
  const [stopLoss, setStopLoss] = useState(1285);
  const [targetPrice, setTargetPrice] = useState(1318);
  const [submitting, setSubmitting] = useState(false);

  const filtered = tab === 'ALL' ? orders : orders.filter((o) => o.status === tab);

  const handleSubmitOrder = async (e: React.FormEvent) => {
    e.preventDefault();
    setSubmitting(true);
    try {
      await api.placeOrder({
        symbol,
        direction,
        entryPrice: Number(entryPrice),
        stopLoss: Number(stopLoss),
        targetPrice: Number(targetPrice),
        confidenceScore: 85,
      });
      onRefresh();
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="space-y-4">
      <Card>
        <CardHeader>
          <h3 className="text-sm font-semibold text-slate-100">Risk-Gated Shoonya Order Ticket</h3>
        </CardHeader>
        <CardContent>
          <form onSubmit={handleSubmitOrder} className="grid grid-cols-2 gap-3 sm:grid-cols-6">
            <div>
              <label className="text-[11px] text-slate-400">Symbol</label>
              <input
                value={symbol}
                onChange={(e) => setSymbol(e.target.value.toUpperCase())}
                className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              />
            </div>
            <div>
              <label className="text-[11px] text-slate-400">Side</label>
              <select
                value={direction}
                onChange={(e) => setDirection(Number(e.target.value))}
                className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              >
                <option value={1}>BUY</option>
                <option value={2}>SELL</option>
              </select>
            </div>
            <div>
              <label className="text-[11px] text-slate-400">Entry (₹)</label>
              <input
                type="number"
                step="0.05"
                value={entryPrice}
                onChange={(e) => setEntryPrice(Number(e.target.value))}
                className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              />
            </div>
            <div>
              <label className="text-[11px] text-slate-400">Stop Loss (₹)</label>
              <input
                type="number"
                step="0.05"
                value={stopLoss}
                onChange={(e) => setStopLoss(Number(e.target.value))}
                className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              />
            </div>
            <div>
              <label className="text-[11px] text-slate-400">Target (₹)</label>
              <input
                type="number"
                step="0.05"
                value={targetPrice}
                onChange={(e) => setTargetPrice(Number(e.target.value))}
                className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              />
            </div>
            <div className="flex items-end">
              <Button type="submit" className="w-full" disabled={submitting}>
                <Send className="h-3.5 w-3.5" /> Submit Order
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>

      <Card>
        <CardHeader className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <FileSpreadsheet className="h-5 w-5 text-sky-400" />
            <h2 className="text-sm font-semibold text-slate-100">Shoonya Orders &amp; API Payloads</h2>
          </div>
          <div className="flex gap-1.5">
            {(['ALL', 'Pending', 'Filled', 'Cancelled', 'Rejected'] as const).map((t) => (
              <Button key={t} size="sm" variant={tab === t ? 'primary' : 'secondary'} onClick={() => setTab(t)}>
                {t}
              </Button>
            ))}
          </div>
        </CardHeader>
        <CardContent className="space-y-3">
          {filtered.length === 0 ? (
            <div className="rounded-lg border border-dashed border-slate-800 p-6 text-center text-xs text-slate-400">
              No Shoonya orders recorded yet.
            </div>
          ) : filtered.map((o) => (
            <div key={o.id} className="rounded-lg border border-slate-800 bg-slate-900/50 p-3 text-xs">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <span className="font-bold text-slate-100">{o.symbol}</span>
                  <Badge variant={o.direction === 'Buy' ? 'success' : 'danger'}>{o.direction.toUpperCase()}</Badge>
                  <Badge
                    variant={
                      o.status === 'Filled'
                        ? 'success'
                        : o.status === 'Rejected'
                          ? 'danger'
                          : o.status === 'Cancelled'
                            ? 'muted'
                            : 'warn'
                    }
                  >
                    {o.status}
                  </Badge>
                  <span className="font-mono text-slate-400">{o.brokerOrderId || 'NO_BROKER_ID'}</span>
                  {o.isPaperTrade && <Badge variant="info">PAPER</Badge>}
                </div>
                <div className="font-mono text-slate-300">
                  Qty: {o.quantity} • Price: ₹{o.price.toFixed(2)} • SL: ₹{o.stopLoss.toFixed(2)} • Tgt: ₹{o.targetPrice.toFixed(2)}
                </div>
              </div>
              {o.rejectionReason && <div className="mt-1.5 text-rose-400">Rejection: {o.rejectionReason}</div>}
              <div className="mt-2 grid grid-cols-1 gap-2 md:grid-cols-2">
                <div className="rounded bg-[#070b12] p-2 font-mono text-[11px] text-slate-300">
                  <div className="mb-1 text-[10px] uppercase text-slate-500">Request Payload</div>
                  <div className="break-all">{o.requestPayloadJson}</div>
                </div>
                <div className="rounded bg-[#070b12] p-2 font-mono text-[11px] text-slate-300">
                  <div className="mb-1 text-[10px] uppercase text-slate-500">Shoonya Response</div>
                  <div className="break-all">{o.responsePayloadJson}</div>
                </div>
              </div>
            </div>
          ))}
        </CardContent>
      </Card>
    </div>
  );
}
