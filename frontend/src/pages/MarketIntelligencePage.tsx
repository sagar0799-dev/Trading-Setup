import { useEffect, useState } from 'react';
import { Award, Compass, Flame, Search, Sparkles } from 'lucide-react';
import { api } from '../services/api';
import type {
  DailyWinnersReport,
  DiscoveredPattern,
  MarketIntelligenceSnapshot,
  MarketMemoryRecord,
  MoverSummary,
  SimilarPatternSearchResult,
} from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function MarketIntelligencePage({ symbols }: { symbols: string[] }) {
  const [snapshot, setSnapshot] = useState<MarketIntelligenceSnapshot | null>(null);
  const [memories, setMemories] = useState<MarketMemoryRecord[]>([]);
  const [patterns, setPatterns] = useState<DiscoveredPattern[]>([]);
  const [similarResult, setSimilarResult] = useState<SimilarPatternSearchResult | null>(null);
  const [searchSymbol, setSearchSymbol] = useState(symbols[0] || 'RELIANCE');
  const [moverTab, setMoverTab] = useState<'gainers' | 'losers' | 'vol' | 'breakouts' | 'pct'>('gainers');
  const [discovering, setDiscovering] = useState(false);
  const [learnSymbolInput, setLearnSymbolInput] = useState('ARROWGREEN');
  const [learnCatalystInput, setLearnCatalystInput] = useState('');
  const [learningStatus, setLearningStatus] = useState<string | null>(null);
  const [learningBusy, setLearningBusy] = useState(false);
  const [dailyWinners, setDailyWinners] = useState<DailyWinnersReport | null>(null);
  const [selectedWinnerDate, setSelectedWinnerDate] = useState('');
  const [analyzingWinners, setAnalyzingWinners] = useState(false);

  const load = async (winnerDate = selectedWinnerDate) => {
    const [snap, mem, pat, win] = await Promise.all([
      api.getIntelligenceSnapshot(),
      api.getMarketMemory(),
      api.getDiscoveredPatterns(),
      api.getDailyWinners(winnerDate).catch(() => null),
    ]);
    setSnapshot(snap);
    setMemories(mem);
    setPatterns(pat);
    if (win) setDailyWinners(win);
  };

  useEffect(() => {
    load().catch(() => {});
  }, []);

  useEffect(() => {
    if (searchSymbol) {
      api.searchSimilarPatterns(searchSymbol).then(setSimilarResult).catch(() => {});
    }
  }, [searchSymbol]);

  const handleDiscover = async () => {
    setDiscovering(true);
    try {
      const updated = await api.discoverPatterns();
      setPatterns(updated);
    } finally {
      setDiscovering(false);
    }
  };

  const handleLearnSymbol = async () => {
    const sym = learnSymbolInput.trim().toUpperCase();
    if (!sym) return;
    setLearningBusy(true);
    setLearningStatus(null);
    try {
      const res = await api.learnBreakoutSymbol(sym, learnCatalystInput.trim());
      setLearningStatus(res.summary);
      setSearchSymbol(sym);
      await load();
    } catch (err) {
      setLearningStatus(err instanceof Error ? err.message : `Failed to learn breakouts for ${sym}`);
    } finally {
      setLearningBusy(false);
    }
  };

  const handleLearnUniverse = async () => {
    setLearningBusy(true);
    setLearningStatus(null);
    try {
      const reports = await api.learnDiscoveryUniverse();
      const totalNew = reports.reduce((acc, r) => acc + r.surgesLearnedCount, 0);
      setLearningStatus(`Evaluated ${reports.length} NSE discovery stocks and learned ${totalNew} new breakout events.`);
      await load();
    } catch (err) {
      setLearningStatus(err instanceof Error ? err.message : 'Discovery learning failed');
    } finally {
      setLearningBusy(false);
    }
  };

  const handleAnalyzeDailyWinners = async () => {
    setAnalyzingWinners(true);
    try {
      const report = await api.analyzeDailyWinners();
      setDailyWinners(report);
      setSelectedWinnerDate(report.tradingDate);
      await load(report.tradingDate);
    } finally {
      setAnalyzingWinners(false);
    }
  };

  const renderMoversTable = (rows: MoverSummary[]) => (
    <table className="w-full text-left text-xs">
      <thead className="border-b border-slate-800 text-slate-400">
        <tr>
          <th className="py-2 pr-3">Symbol</th>
          <th className="py-2 pr-3">Sector / Industry</th>
          <th className="py-2 pr-3">Price (₹)</th>
          <th className="py-2 pr-3">Move %</th>
          <th className="py-2 pr-3">RVOL</th>
          <th className="py-2">Signal Tag</th>
        </tr>
      </thead>
      <tbody className="divide-y divide-slate-800/60">
        {rows.length === 0 ? (
          <tr>
            <td colSpan={6} className="py-4 text-center text-slate-500">
              No symbols currently in this threshold bucket.
            </td>
          </tr>
        ) : (
          rows.map((m, idx) => (
            <tr key={`${m.symbol}-${idx}`}>
              <td className="py-2 pr-3 font-bold text-slate-100">{m.symbol}</td>
              <td className="py-2 pr-3 text-slate-400">
                {m.sector} <span className="text-slate-600">/ {m.industry}</span>
              </td>
              <td className="py-2 pr-3 font-mono">₹{m.price.toFixed(2)}</td>
              <td className={`py-2 pr-3 font-mono font-bold ${m.changePercent >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                {m.changePercent >= 0 ? '+' : ''}
                {m.changePercent.toFixed(2)}%
              </td>
              <td className="py-2 pr-3 font-mono text-sky-400">{m.relativeVolume}x</td>
              <td className="py-2">
                <Badge variant="info">{m.categoryTag}</Badge>
              </td>
            </tr>
          ))
        )}
      </tbody>
    </table>
  );

  return (
    <div className="space-y-4">
      {/* Daily Top Return Winners & Winning Conditions */}
      <Card>
        <CardHeader className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <Award className="h-5 w-5 text-emerald-400" />
            <div>
              <h2 className="text-sm font-semibold text-slate-100">
                Daily Top Return Winners &amp; Why They Rallied ({dailyWinners?.tradingDate || 'Today'})
              </h2>
              <p className="text-xs text-slate-400">
                {dailyWinners?.summary || 'Scans NSE gainers daily, extracts RVOL/compression/breakout/EMA/RSI/news conditions & feeds AI BUY scoring.'}
              </p>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {dailyWinners && dailyWinners.availableDates.length > 0 && (
              <select
                value={selectedWinnerDate || dailyWinners.tradingDate}
                onChange={(e) => {
                  setSelectedWinnerDate(e.target.value);
                  load(e.target.value).catch(() => {});
                }}
                className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              >
                {dailyWinners.availableDates.map((d) => (
                  <option key={d} value={d}>
                    {d}
                  </option>
                ))}
              </select>
            )}
            <Button size="sm" onClick={handleAnalyzeDailyWinners} disabled={analyzingWinners}>
              {analyzingWinners ? 'Scanning NSE Gainers...' : 'Scan Daily Top Winners'}
            </Button>
          </div>
        </CardHeader>
        <CardContent className="space-y-3 text-xs">
          {dailyWinners && dailyWinners.topConditions.length > 0 && (
            <div className="flex flex-wrap gap-2 rounded-lg border border-slate-800 bg-[#090d16] p-2.5">
              <span className="font-semibold text-slate-300">Most Common Winning Conditions:</span>
              {dailyWinners.topConditions.slice(0, 6).map((c) => (
                <Badge key={c.condition} variant="success">
                  {c.condition} • {c.sharePercent}% (Avg +{c.avgWinnerReturnPercent}%)
                </Badge>
              ))}
            </div>
          )}

          {!dailyWinners || dailyWinners.winners.length === 0 ? (
            <div className="rounded border border-dashed border-slate-800 p-4 text-center text-slate-400">
              No daily top winners scanned yet. Click &quot;Scan Daily Top Winners&quot; (or wait for EOD market close processing) to inspect today&apos;s highest-return NSE stocks and their exact breakout conditions.
            </div>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-slate-800 text-slate-400">
                  <tr>
                    <th className="py-2 pr-3">#</th>
                    <th className="py-2 pr-3">Stock</th>
                    <th className="py-2 pr-3">Return %</th>
                    <th className="py-2 pr-3">Price (₹)</th>
                    <th className="py-2 pr-3">RVOL</th>
                    <th className="py-2 pr-3">Compression</th>
                    <th className="py-2 pr-3">Winning Conditions</th>
                    <th className="py-2">T+1</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-800/60">
                  {dailyWinners.winners.map((w) => (
                    <tr key={w.id}>
                      <td className="py-2 pr-3 font-mono text-slate-400">{w.rank}</td>
                      <td className="py-2 pr-3">
                        <div className="font-bold text-slate-100">{w.symbol}</div>
                        <div className="text-[10px] text-slate-400">{w.companyName}</div>
                      </td>
                      <td className="py-2 pr-3 font-mono font-bold text-emerald-400">+{w.returnPercent.toFixed(2)}%</td>
                      <td className="py-2 pr-3 font-mono">₹{w.closePrice.toFixed(2)}</td>
                      <td className="py-2 pr-3 font-mono text-sky-400">{w.relativeVolume}x</td>
                      <td className="py-2 pr-3 font-mono text-slate-300">{w.volumeCompressionRatio}x</td>
                      <td className="py-2 pr-3">
                        <div className="flex flex-wrap gap-1">
                          {w.winningConditionsCsv.split(',').map((tag) => (
                            <Badge key={tag.trim()} variant="info">
                              {tag.trim()}
                            </Badge>
                          ))}
                        </div>
                        <div className="mt-1 text-[10px] text-slate-400">{w.rootCauseAnalysis}</div>
                      </td>
                      <td className="py-2 font-mono">
                        {w.nextDayReturnPercent == null ? (
                          <span className="text-slate-500">Pending</span>
                        ) : (
                          <span className={w.nextDayReturnPercent >= 0 ? 'text-emerald-400' : 'text-rose-400'}>
                            {w.nextDayReturnPercent >= 0 ? '+' : ''}
                            {w.nextDayReturnPercent.toFixed(2)}%
                          </span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </CardContent>
      </Card>

      {/* Market Breadth & Sector Rotation */}
      {snapshot && (
        <Card>
          <CardHeader className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <Compass className="h-5 w-5 text-sky-400" />
              <div>
                <h2 className="text-sm font-semibold text-slate-100">Market Breadth &amp; Sector Rotation</h2>
                <p className="text-xs text-slate-400">
                  Advancing: {snapshot.marketBreadth.advancing} • Declining: {snapshot.marketBreadth.declining} • A/D Ratio:{' '}
                  {snapshot.marketBreadth.advanceDeclineRatio} ({snapshot.marketBreadth.marketTone})
                </p>
              </div>
            </div>
          </CardHeader>
          <CardContent className="grid grid-cols-2 gap-2.5 sm:grid-cols-4 lg:grid-cols-6">
            {snapshot.sectorRotation.map((s) => (
              <div key={s.sector} className="rounded-lg border border-slate-800 bg-[#090d16] p-2.5 text-xs">
                <div className="font-semibold text-slate-200">{s.sector}</div>
                <div className={`mt-0.5 font-mono text-sm font-bold ${s.avgChangePercent >= 0 ? 'text-emerald-400' : 'text-rose-400'}`}>
                  {s.avgChangePercent >= 0 ? '+' : ''}
                  {s.avgChangePercent}%
                </div>
                <div className="mt-1 text-[10px] text-slate-400">
                  {s.advancingCount} Adv / {s.decliningCount} Dec • {s.status}
                </div>
              </div>
            ))}
          </CardContent>
        </Card>
      )}

      {/* Movers, Volume Spikes & Breakouts */}
      {snapshot && (
        <Card>
          <CardHeader className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <Flame className="h-5 w-5 text-amber-400" />
              <h3 className="text-sm font-semibold text-slate-100">Market-Wide Movers, Volume Spikes &amp; Breakouts</h3>
            </div>
            <div className="flex flex-wrap gap-1.5">
              {(
                [
                  ['gainers', `Top Gainers (${snapshot.topGainers.length})`],
                  ['losers', `Top Losers (${snapshot.topLosers.length})`],
                  ['pct', `+3%/+5%/+7%/+9% (${snapshot.gainersOver3Pct.length})`],
                  ['vol', `Volume Spikes (${snapshot.volumeSpikes.length})`],
                  ['breakouts', `52W/Gaps (${snapshot.breakoutsAndHighs.length + snapshot.gapAndCircuitAlerts.length})`],
                ] as const
              ).map(([id, label]) => (
                <Button key={id} size="sm" variant={moverTab === id ? 'primary' : 'secondary'} onClick={() => setMoverTab(id)}>
                  {label}
                </Button>
              ))}
            </div>
          </CardHeader>
          <CardContent className="overflow-x-auto">
            {moverTab === 'gainers' && renderMoversTable(snapshot.topGainers)}
            {moverTab === 'losers' && renderMoversTable(snapshot.topLosers)}
            {moverTab === 'pct' && renderMoversTable(snapshot.gainersOver3Pct)}
            {moverTab === 'vol' && renderMoversTable(snapshot.volumeSpikes)}
            {moverTab === 'breakouts' && renderMoversTable([...snapshot.breakoutsAndHighs, ...snapshot.gapAndCircuitAlerts])}
          </CardContent>
        </Card>
      )}

      {/* Pattern Discovery Engine & Similar Pattern Search */}
      <Card>
        <CardHeader className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h3 className="text-sm font-semibold text-slate-100">Self-Learning Breakout Strategy Engine</h3>
            <p className="text-xs text-slate-400">
              Ingest real surges (e.g. ARROWGREEN, UJINPHARMA) to learn RVOL compression, catalysts &amp; T+1 outcomes for autonomous buying
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <input
              type="text"
              value={learnSymbolInput}
              onChange={(e) => setLearnSymbolInput(e.target.value.toUpperCase())}
              placeholder="NSE Symbol (e.g. ARROWGREEN)"
              className="w-40 rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 font-mono text-xs text-slate-100"
            />
            <input
              type="text"
              value={learnCatalystInput}
              onChange={(e) => setLearnCatalystInput(e.target.value)}
              placeholder="Optional catalyst note (e.g. Patent / Board Meet)"
              className="w-56 rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
            />
            <Button size="sm" onClick={handleLearnSymbol} disabled={learningBusy}>
              {learningBusy ? 'Learning...' : 'Learn Stock'}
            </Button>
            <Button size="sm" variant="secondary" onClick={handleLearnUniverse} disabled={learningBusy}>
              Learn All Discovery Movers
            </Button>
          </div>
        </CardHeader>
        {learningStatus && (
          <CardContent className="pt-0 text-xs text-emerald-400">{learningStatus}</CardContent>
        )}
      </Card>

      <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
        <Card>
          <CardHeader className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <Sparkles className="h-5 w-5 text-sky-400" />
              <h3 className="text-sm font-semibold text-slate-100">Pattern Discovery Engine ({patterns.length})</h3>
            </div>
            <Button size="sm" onClick={handleDiscover} disabled={discovering}>
              {discovering ? 'Discovering...' : 'Discover Patterns'}
            </Button>
          </CardHeader>
          <CardContent className="space-y-2.5 text-xs">
            {patterns.length === 0 ? (
              <div className="rounded border border-dashed border-slate-800 p-4 text-center text-slate-400">
                No Matching Historical Pattern Found yet. Patterns are discovered automatically from real Market Memory events.
              </div>
            ) : patterns.map((p) => (
              <div key={p.id} className="rounded-lg border border-slate-800 bg-[#090d16] p-3">
                <div className="flex items-center justify-between gap-2">
                  <span className="font-bold text-slate-100">{p.patternName}</span>
                  <Badge variant={p.validated ? 'success' : 'warn'}>{p.confidenceScore}% Conf</Badge>
                </div>
                <p className="mt-1 text-slate-400">{p.description}</p>
                <div className="mt-2 flex flex-wrap gap-3 font-mono text-[11px] text-slate-300">
                  <span>Occurrences: {p.occurrencesCount}</span>
                  <span className="text-emerald-400">Win Rate: {p.winRatePercent}%</span>
                  <span>Avg Return: +{p.avgReturnPercent}%</span>
                  <span>Hold: {p.avgHoldingDays}d</span>
                </div>
              </div>
            ))}
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <Search className="h-5 w-5 text-sky-400" />
              <h3 className="text-sm font-semibold text-slate-100">Similar Pattern Search</h3>
            </div>
            <select
              value={searchSymbol}
              onChange={(e) => setSearchSymbol(e.target.value)}
              className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-xs text-slate-100"
            >
              {symbols.map((s) => (
                <option key={s} value={s}>
                  {s}
                </option>
              ))}
            </select>
          </CardHeader>
          <CardContent className="space-y-3 text-xs">
            {similarResult && (
              <>
                <div className="grid grid-cols-2 gap-2 sm:grid-cols-5">
                  <div className="rounded border border-slate-800 bg-[#090d16] p-2">
                    <div className="text-[10px] text-slate-400">Found</div>
                    <div className="font-mono text-sm font-bold text-slate-100">{similarResult.foundMatchesCount}</div>
                  </div>
                  <div className="rounded border border-slate-800 bg-[#090d16] p-2">
                    <div className="text-[10px] text-slate-400">Win Rate</div>
                    <div className="font-mono text-sm font-bold text-emerald-400">{similarResult.winRatePercent}%</div>
                  </div>
                  <div className="rounded border border-slate-800 bg-[#090d16] p-2">
                    <div className="text-[10px] text-slate-400">Avg Return</div>
                    <div className="font-mono text-sm font-bold text-sky-400">{similarResult.avgReturnPercent}%</div>
                  </div>
                  <div className="rounded border border-slate-800 bg-[#090d16] p-2">
                    <div className="text-[10px] text-slate-400">Avg Hold</div>
                    <div className="font-mono text-sm font-bold text-slate-200">{similarResult.avgHoldingDays}d</div>
                  </div>
                  <div className="rounded border border-slate-800 bg-[#090d16] p-2">
                    <div className="text-[10px] text-slate-400">Confidence</div>
                    <div className="font-mono text-sm font-bold text-emerald-400">{similarResult.confidenceScore}%</div>
                  </div>
                </div>
                <div className="space-y-2 max-h-56 overflow-y-auto">
                  {similarResult.matchingEvents.slice(0, 6).map((ev) => (
                    <div key={ev.id} className="rounded border border-slate-800/80 bg-slate-900/40 p-2.5">
                      <div className="flex items-center justify-between">
                        <span className="font-semibold text-slate-200">
                          {ev.symbol} • {ev.moveCategory} ({ev.eventDate})
                        </span>
                        <Badge variant={ev.priceMovePercent >= 0 ? 'success' : 'danger'}>
                          {ev.priceMovePercent >= 0 ? '+' : ''}
                          {ev.priceMovePercent}%
                        </Badge>
                      </div>
                      <p className="mt-1 text-[11px] text-slate-400">{ev.rootCauseExplanation}</p>
                    </div>
                  ))}
                </div>
              </>
            )}
          </CardContent>
        </Card>
      </div>

      {/* Proprietary Market Memory Database + Root Cause Analysis */}
      <Card>
        <CardHeader>
          <h3 className="text-sm font-semibold text-slate-100">
            Market Memory Database &amp; Automatic Root Cause Analysis ({memories.length} Events Indexed)
          </h3>
        </CardHeader>
        <CardContent className="space-y-2.5 text-xs">
          {memories.length === 0 ? (
            <div className="rounded border border-dashed border-slate-800 p-4 text-center text-slate-400">
              No market memory events recorded yet — waiting for live market data and significant price/volume moves.
            </div>
          ) : memories.map((m) => (
            <div key={m.id} className="rounded-lg border border-slate-800 bg-[#090d16] p-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <span className="font-bold text-slate-100">{m.symbol}</span>
                  <Badge variant="muted">{m.sector} / {m.industry}</Badge>
                  <Badge variant={m.priceMovePercent >= 0 ? 'success' : 'danger'}>{m.moveCategory}</Badge>
                  <span className="font-mono text-slate-400">{m.eventDate} {m.eventTimeIst} IST</span>
                </div>
                <div className="font-mono text-slate-300">
                  RVOL: {m.relativeVolume}x • Del%: {m.deliveryPercent}% • Buy/Sell: {m.buyerSellerRatio}x • Outcome:{' '}
                  <strong className="text-sky-400">{m.finalOutcome}</strong>
                </div>
              </div>
              <p className="mt-1.5 text-slate-300">
                <strong className="text-sky-400">Root Cause:</strong> {m.rootCauseExplanation}
              </p>
            </div>
          ))}
        </CardContent>
      </Card>
    </div>
  );
}
