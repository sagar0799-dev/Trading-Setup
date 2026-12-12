import { useEffect, useRef } from 'react';
import { createChart, ColorType, type UTCTimestamp } from 'lightweight-charts';
import type { MarketCandle } from '../types/atos';

export function CandlestickChart({
  candles,
  symbol,
  height = 340,
}: {
  candles: MarketCandle[];
  symbol: string;
  height?: number;
}) {
  const containerRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!containerRef.current || candles.length === 0) return;

    const chart = createChart(containerRef.current, {
      layout: {
        background: { type: ColorType.Solid, color: '#0b111e' },
        textColor: '#94a3b8',
      },
      grid: {
        vertLines: { color: '#162033' },
        horzLines: { color: '#162033' },
      },
      width: containerRef.current.clientWidth,
      height,
      timeScale: {
        timeVisible: true,
        secondsVisible: false,
        borderColor: '#1e293b',
      },
      rightPriceScale: {
        borderColor: '#1e293b',
      },
    });

    const candleSeries = chart.addCandlestickSeries({
      upColor: '#10b981',
      downColor: '#ef4444',
      borderVisible: false,
      wickUpColor: '#10b981',
      wickDownColor: '#ef4444',
    });

    const emaSeries = chart.addLineSeries({
      color: '#38bdf8',
      lineWidth: 2,
      title: 'EMA20',
    });

    const sorted = [...candles].sort(
      (a, b) => new Date(a.timestampUtc).getTime() - new Date(b.timestampUtc).getTime()
    );

    const seenTimes = new Set<number>();
    const bars: { time: UTCTimestamp; open: number; high: number; low: number; close: number }[] = [];
    const emaData: { time: UTCTimestamp; value: number }[] = [];

    let ema = sorted[0]?.close ?? 0;
    const alpha = 2 / 21;

    for (const c of sorted) {
      const t = Math.floor(new Date(c.timestampUtc).getTime() / 1000);
      if (seenTimes.has(t)) continue;
      seenTimes.add(t);
      ema = alpha * c.close + (1 - alpha) * ema;
      bars.push({
        time: t as UTCTimestamp,
        open: c.open,
        high: c.high,
        low: c.low,
        close: c.close,
      });
      emaData.push({ time: t as UTCTimestamp, value: Number(ema.toFixed(2)) });
    }

    candleSeries.setData(bars);
    emaSeries.setData(emaData);
    chart.timeScale().fitContent();

    const handleResize = () => {
      if (containerRef.current) {
        chart.applyOptions({ width: containerRef.current.clientWidth });
      }
    };
    window.addEventListener('resize', handleResize);

    return () => {
      window.removeEventListener('resize', handleResize);
      chart.remove();
    };
  }, [candles, symbol, height]);

  return (
    <div className="relative w-full overflow-hidden rounded-lg border border-slate-800/80 bg-[#0b111e]">
      <div className="flex items-center justify-between border-b border-slate-800/70 px-3 py-1.5 text-xs">
        <span className="font-semibold text-slate-200">{symbol || 'NSE'} • 5m (TradingView Lightweight)</span>
        <span className="text-sky-400">EMA 20 Overlay</span>
      </div>
      {candles.length === 0 ? (
        <div className="flex flex-col items-center justify-center text-xs text-slate-400" style={{ height }}>
          <p className="font-semibold text-slate-300">Historical Data Not Yet Downloaded</p>
          <p className="mt-1 text-[11px] text-slate-500">Click &quot;Fetch Live Data&quot; to download real OHLCV bars from Yahoo Finance / NSE.</p>
        </div>
      ) : (
        <div ref={containerRef} className="w-full" />
      )}
    </div>
  );
}
