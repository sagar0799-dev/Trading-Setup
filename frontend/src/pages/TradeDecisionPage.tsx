import { BrainCircuit, CheckCircle2, HelpCircle, XCircle } from 'lucide-react';
import type { TradeDecision } from '../types/atos';
import { Badge, Card, CardContent, CardHeader } from '../components/ui/primitives';

interface HierarchyStep {
  step: number;
  name: string;
  status: string;
  detail: string;
}

interface ChecklistItem {
  question: string;
  status: string;
  answer: string;
}

interface StructuredRationale {
  why_selected?: string;
  why_better_than_peers?: string;
  supporting_evidence?: string;
  risks_existing?: string;
  invalidation_conditions?: string;
  exit_conditions?: string;
  learning_takeaway?: string;
}

function safeParse<T>(raw: string | undefined, fallback: T): T {
  if (!raw) return fallback;
  try {
    return JSON.parse(raw) as T;
  } catch {
    return fallback;
  }
}

export function TradeDecisionPage({ decisions }: { decisions: TradeDecision[] }) {
  return (
    <div className="space-y-4">
      <Card>
        <CardHeader className="flex items-center gap-2">
          <BrainCircuit className="h-5 w-5 text-sky-400" />
          <div>
            <h2 className="text-sm font-semibold text-slate-100">
              Institutional Trade Decision Audit (9-Step Hierarchy &amp; 11-Point Checklist)
            </h2>
            <p className="text-xs text-slate-400">
              Capital Preservation &rarr; Risk &rarr; Context &rarr; News &rarr; History &rarr; Order Flow &rarr; Volume &rarr; Technicals &rarr; Execution
            </p>
          </div>
        </CardHeader>
        <CardContent className="space-y-5">
          {decisions.length === 0 ? (
            <div className="rounded-lg border border-dashed border-slate-800 p-6 text-center text-xs text-slate-400">
              No AI trade decisions recorded yet. Fetch live NSE data and run analysis in Market Scanner.
            </div>
          ) : decisions.map((d) => {
            const factorRows = [
              ['Technical (15%)', d.technicalScore],
              ['Price Action (15%)', d.priceActionScore],
              ['Volume (15%)', d.volumeScore],
              ['Order Flow (10%)', d.orderFlowScore],
              ['Historical (10%)', d.historicalScore],
              ['News (10%)', d.newsScore],
              ['Market Trend (10%)', d.marketTrendScore],
              ['Sector (5%)', d.sectorScore],
              ['Volatility (5%)', d.volatilityScore],
              ['Risk/Reward (5%)', d.riskRewardScore],
              ['AI Confidence (10%)', d.aiConfidenceScore],
            ] as const;

            const isNoTrade = d.decision === 'NoTrade' || d.decision === 'NO TRADE';
            const hierarchy = safeParse<HierarchyStep[]>(d.decisionHierarchyJson, []);
            const checklist = safeParse<ChecklistItem[]>(d.traderChecklistJson, []);
            const rationale = safeParse<StructuredRationale>(d.structuredRationaleJson, {});

            return (
              <div key={d.id} className="rounded-xl border border-slate-800 bg-slate-900/50 p-4 space-y-4">
                <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 pb-3">
                  <div className="flex items-center gap-2.5">
                    <span className="text-base font-bold text-slate-100">{d.symbol}</span>
                    <Badge variant={isNoTrade ? 'warn' : d.decision === 'Buy' ? 'success' : 'danger'}>
                      {isNoTrade ? 'NO TRADE' : d.decision.toUpperCase()}
                    </Badge>
                    <Badge variant={d.riskApproved ? 'success' : 'danger'}>
                      {d.riskApproved ? 'Risk Approved' : 'Risk/Gate Blocked'}
                    </Badge>
                    <Badge variant="info">Regime: {d.marketRegime}</Badge>
                  </div>
                  <div className="text-right">
                    <span className="text-xs text-slate-400">Final Weighted Score: </span>
                    <span className="font-mono text-base font-bold text-sky-400">{d.finalScore.toFixed(1)}%</span>
                    <span className="ml-2 text-xs text-slate-500">(Min {d.confidenceThreshold}%)</span>
                  </div>
                </div>

                {/* 11-Factor Score Grid */}
                <div className="grid grid-cols-2 gap-2 sm:grid-cols-4 lg:grid-cols-6">
                  {factorRows.map(([label, val]) => (
                    <div key={label} className="rounded-lg border border-slate-800/80 bg-[#090d16] p-2">
                      <div className="text-[11px] text-slate-400">{label}</div>
                      <div className="mt-0.5 font-mono text-sm font-semibold text-slate-100">{Number(val).toFixed(1)}</div>
                    </div>
                  ))}
                  <div className="rounded-lg border border-sky-500/30 bg-sky-500/10 p-2">
                    <div className="text-[11px] text-sky-300">Final Score</div>
                    <div className="mt-0.5 font-mono text-sm font-bold text-sky-400">{d.finalScore.toFixed(1)}%</div>
                  </div>
                </div>

                {/* 9-Step Decision Hierarchy Gate */}
                {hierarchy.length > 0 && (
                  <div>
                    <div className="mb-2 text-xs font-semibold uppercase tracking-wider text-sky-400">
                      Decision Hierarchy (1 &rarr; 9)
                    </div>
                    <div className="grid grid-cols-1 gap-2 md:grid-cols-3">
                      {hierarchy.map((step) => (
                        <div key={step.step} className="rounded-lg border border-slate-800 bg-[#090d16] p-2.5 text-xs">
                          <div className="flex items-center justify-between">
                            <span className="font-semibold text-slate-200">
                              {step.step}. {step.name}
                            </span>
                            <Badge
                              variant={
                                step.status === 'PASS' || step.status === 'READY'
                                  ? 'success'
                                  : 'danger'
                              }
                            >
                              {step.status}
                            </Badge>
                          </div>
                          <div className="mt-1 text-[11px] text-slate-400">{step.detail}</div>
                        </div>
                      ))}
                    </div>
                  </div>
                )}

                {/* 7-Part Plain-English Rationale */}
                {rationale.why_selected && (
                  <div className="rounded-lg border border-slate-800 bg-[#090d16] p-3 text-xs space-y-1.5">
                    <div className="font-semibold uppercase tracking-wider text-sky-400">
                      Plain-English Institutional Rationale
                    </div>
                    <p><strong className="text-slate-300">1. Why Selected:</strong> <span className="text-slate-200">{rationale.why_selected}</span></p>
                    <p><strong className="text-slate-300">2. Why Better Than Peers:</strong> <span className="text-slate-300">{rationale.why_better_than_peers}</span></p>
                    <p><strong className="text-slate-300">3. Supporting Evidence:</strong> <span className="text-slate-300">{rationale.supporting_evidence}</span></p>
                    <p><strong className="text-slate-300">4. Existing Risks:</strong> <span className="text-amber-300/90">{rationale.risks_existing}</span></p>
                    <p><strong className="text-slate-300">5. Invalidation Conditions:</strong> <span className="text-rose-300/90">{rationale.invalidation_conditions}</span></p>
                    <p><strong className="text-slate-300">6. Exit Conditions:</strong> <span className="text-slate-300">{rationale.exit_conditions}</span></p>
                    <p><strong className="text-slate-300">7. Learning Takeaway:</strong> <span className="text-emerald-300/90">{rationale.learning_takeaway}</span></p>
                  </div>
                )}

                {/* 11-Question Professional Trader Checklist */}
                {checklist.length > 0 && (
                  <details className="rounded-lg border border-slate-800 bg-[#090d16] p-3 text-xs">
                    <summary className="cursor-pointer font-semibold text-slate-200">
                      Professional Trader Pre-Trade Checklist ({checklist.length} checks)
                    </summary>
                    <div className="mt-2 space-y-1.5">
                      {checklist.map((c, idx) => (
                        <div key={idx} className="flex items-start gap-2 border-t border-slate-800/60 pt-1.5">
                          {c.status === 'PASS' ? (
                            <CheckCircle2 className="mt-0.5 h-3.5 w-3.5 shrink-0 text-emerald-400" />
                          ) : c.status === 'UNCERTAIN' ? (
                            <HelpCircle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-amber-400" />
                          ) : (
                            <XCircle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-rose-400" />
                          )}
                          <div>
                            <div className="font-medium text-slate-200">{c.question}</div>
                            <div className="text-slate-400">{c.answer}</div>
                          </div>
                        </div>
                      ))}
                    </div>
                  </details>
                )}

                <div className="flex flex-wrap gap-4 pt-1 font-mono text-[11px] text-slate-400">
                  <span>Entry: ₹{d.suggestedEntry.toFixed(2)}</span>
                  <span>StopLoss: ₹{d.suggestedStopLoss.toFixed(2)}</span>
                  <span>Target: ₹{d.suggestedTarget.toFixed(2)}</span>
                  <span>Sized Qty: {d.suggestedQuantity}</span>
                  <span>Pattern: {d.patternMatchSummary}</span>
                </div>
              </div>
            );
          })}
        </CardContent>
      </Card>
    </div>
  );
}
