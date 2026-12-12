import { useCallback, useEffect, useState } from 'react';
import {
  Activity,
  BookOpen,
  BookText,
  Bot,
  BrainCircuit,
  Compass,
  Cpu,
  Database,
  FileSpreadsheet,
  History,
  LayoutDashboard,
  LineChart,
  MessageSquare,
  PieChart,
  Radar,
  Settings,
  Terminal,
} from 'lucide-react';
import { api, createTradingHubConnection } from './services/api';
import type {
  AgentState,
  BackgroundServiceHealth,
  DashboardDto,
  DataSourceState,
  GrowwConnectionStatus,
  LivePositionCard,
  MarketQuoteSnapshot,
  PaperTradingSummary,
  ShoonyaConnectionStatus,
  SystemEvent,
  SystemSettings,
  TradeDecision,
  TradeOrder,
} from './types/atos';
import { Badge, Button } from './components/ui/primitives';
import { TimeTravelModal } from './components/TimeTravelModal';
import { DashboardPage } from './pages/DashboardPage';
import { PortfolioPage } from './pages/PortfolioPage';
import { LedgerPage } from './pages/LedgerPage';
import { MarketIntelligencePage } from './pages/MarketIntelligencePage';
import { AgentsPage } from './pages/AgentsPage';
import { DataSourcesPage } from './pages/DataSourcesPage';
import { LiveConsolePage } from './pages/LiveConsolePage';
import { ScannerPage } from './pages/ScannerPage';
import { TradeDecisionPage } from './pages/TradeDecisionPage';
import { OrdersPage } from './pages/OrdersPage';
import { LearningPage } from './pages/LearningPage';
import { BacktestingPage } from './pages/BacktestingPage';
import { SettingsPage } from './pages/SettingsPage';
import { AssistantPage } from './pages/AssistantPage';

type NavTab =
  | 'dashboard'
  | 'intelligence'
  | 'portfolio'
  | 'ledger'
  | 'agents'
  | 'sources'
  | 'console'
  | 'scanner'
  | 'decisions'
  | 'orders'
  | 'learning'
  | 'backtesting'
  | 'settings'
  | 'assistant';

const NAV_ITEMS: { id: NavTab; label: string; icon: React.ComponentType<{ className?: string }> }[] = [
  { id: 'dashboard', label: 'Dashboard', icon: LayoutDashboard },
  { id: 'intelligence', label: 'Market Intelligence', icon: Compass },
  { id: 'portfolio', label: 'Portfolio & Paper', icon: PieChart },
  { id: 'ledger', label: 'Trade Ledger', icon: BookText },
  { id: 'console', label: 'Live Event Console', icon: Terminal },
  { id: 'scanner', label: 'Market Scanner', icon: Radar },
  { id: 'decisions', label: 'Trade Decisions', icon: BrainCircuit },
  { id: 'orders', label: 'Orders (Shoonya)', icon: FileSpreadsheet },
  { id: 'agents', label: 'Agents & Services', icon: Bot },
  { id: 'sources', label: 'Data Sources', icon: Database },
  { id: 'learning', label: 'Historical Learning', icon: BookOpen },
  { id: 'backtesting', label: 'Backtesting', icon: LineChart },
  { id: 'assistant', label: 'AI Assistant', icon: MessageSquare },
  { id: 'settings', label: 'Settings', icon: Settings },
];

export default function App() {
  const [activeTab, setActiveTab] = useState<NavTab>('dashboard');
  const [timeTravelOpen, setTimeTravelOpen] = useState(false);
  const [signalRStatus, setSignalRStatus] = useState<'connected' | 'connecting' | 'offline'>('connecting');

  const [dashboard, setDashboard] = useState<DashboardDto | null>(null);
  const [agents, setAgents] = useState<AgentState[]>([]);
  const [dataSources, setDataSources] = useState<DataSourceState[]>([]);
  const [events, setEvents] = useState<SystemEvent[]>([]);
  const [quotes, setQuotes] = useState<MarketQuoteSnapshot[]>([]);
  const [decisions, setDecisions] = useState<TradeDecision[]>([]);
  const [orders, setOrders] = useState<TradeOrder[]>([]);
  const [settings, setSettings] = useState<SystemSettings | null>(null);
  const [paperSummary, setPaperSummary] = useState<PaperTradingSummary | null>(null);
  const [livePositions, setLivePositions] = useState<LivePositionCard[]>([]);
  const [supervisedServices, setSupervisedServices] = useState<BackgroundServiceHealth[]>([]);
  const [shoonyaStatus, setShoonyaStatus] = useState<ShoonyaConnectionStatus | null>(null);
  const [growwStatus, setGrowwStatus] = useState<GrowwConnectionStatus | null>(null);

  const loadAll = useCallback(async () => {
    try {
      const [d, ev, sc, dec, ord, st, ps, lp, svcs, sh, gr] = await Promise.all([
        api.getDashboard(),
        api.getEvents(150),
        api.getScanner(),
        api.getDecisions(50),
        api.getOrders(),
        api.getSettings(),
        api.getPaperSummary(),
        api.getLivePositions(),
        api.getSupervisedServices(),
        api.getShoonyaStatus(),
        api.getGrowwStatus(),
      ]);
      setDashboard(d);
      setAgents(d.agents);
      setDataSources(d.dataSources);
      setEvents(ev);
      setQuotes(sc);
      setDecisions(dec);
      setOrders(ord);
      setSettings(st);
      setPaperSummary(ps);
      setLivePositions(lp);
      setSupervisedServices(svcs);
      setShoonyaStatus(sh);
      setGrowwStatus(gr);
    } catch {
      // Backend may still be booting
    }
  }, []);

  useEffect(() => {
    loadAll();
    const interval = setInterval(loadAll, 15000);
    return () => clearInterval(interval);
  }, [loadAll]);

  useEffect(() => {
    const conn = createTradingHubConnection();

    conn.on('SystemEvent', (evt: SystemEvent) => {
      setEvents((prev) => [evt, ...prev].slice(0, 300));
    });

    conn.on('MarketQuote', (quote: MarketQuoteSnapshot) => {
      setQuotes((prev) => {
        const idx = prev.findIndex((q) => q.symbol === quote.symbol);
        if (idx === -1) return [quote, ...prev];
        const copy = [...prev];
        copy[idx] = quote;
        return copy;
      });
    });

    conn.on('AgentState', (agent: AgentState) => {
      setAgents((prev) => prev.map((a) => (a.agentName === agent.agentName ? agent : a)));
    });

    conn.on('TradeDecision', (dec: TradeDecision) => {
      setDecisions((prev) => [dec, ...prev.filter((x) => x.id !== dec.id)].slice(0, 50));
    });

    conn.on('TradeOrder', (ord: TradeOrder) => {
      setOrders((prev) => [ord, ...prev.filter((x) => x.id !== ord.id)]);
    });

    conn
      .start()
      .then(() => {
        setSignalRStatus('connected');
        conn.invoke('JoinDashboard').catch(() => {});
      })
      .catch(() => setSignalRStatus('offline'));

    conn.onreconnecting(() => setSignalRStatus('connecting'));
    conn.onreconnected(() => setSignalRStatus('connected'));
    conn.onclose(() => setSignalRStatus('offline'));

    return () => {
      conn.stop();
    };
  }, []);

  return (
    <div className="flex min-h-screen bg-[#090d16] text-slate-100">
      {/* Left Navigation Sidebar */}
      <aside className="flex w-60 shrink-0 flex-col border-r border-slate-800/80 bg-[#0b101b]">
        <div className="flex items-center gap-2.5 border-b border-slate-800/80 px-4 py-4">
          <div className="flex h-9 w-9 items-center justify-center rounded-lg bg-sky-500/15 text-sky-400">
            <Cpu className="h-5 w-5" />
          </div>
          <div>
            <div className="text-sm font-bold tracking-wide text-slate-100">ATOS OS</div>
            <div className="text-[10px] uppercase tracking-wider text-slate-400">Quant Trading Kernel</div>
          </div>
        </div>

        <nav className="flex-1 space-y-1 p-2.5">
          {NAV_ITEMS.map(({ id, label, icon: Icon }) => {
            const active = activeTab === id;
            return (
              <button
                key={id}
                onClick={() => setActiveTab(id)}
                className={`flex w-full items-center gap-2.5 rounded-lg px-3 py-2 text-xs font-medium transition ${
                  active
                    ? 'bg-sky-500/15 text-sky-400 border border-sky-500/30'
                    : 'text-slate-400 hover:bg-slate-800/60 hover:text-slate-200'
                }`}
              >
                <Icon className="h-4 w-4 shrink-0" />
                <span>{label}</span>
              </button>
            );
          })}
        </nav>

        <div className="border-t border-slate-800/80 p-3 text-[11px] text-slate-400">
          <div className="flex items-center justify-between">
            <span>Capital Protection</span>
            <Badge variant="success">1% Max Loss</Badge>
          </div>
          <div className="mt-1.5 flex items-center justify-between">
            <span>SignalR Stream</span>
            <Badge variant={signalRStatus === 'connected' ? 'success' : signalRStatus === 'connecting' ? 'warn' : 'danger'}>
              {signalRStatus}
            </Badge>
          </div>
        </div>
      </aside>

      {/* Main OS Workspace */}
      <div className="flex flex-1 flex-col overflow-hidden">
        <header className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-800/80 bg-[#0b101b]/90 px-5 py-3">
          <div className="flex items-center gap-3">
            <h1 className="text-sm font-bold text-slate-100">
              {NAV_ITEMS.find((n) => n.id === activeTab)?.label}
            </h1>
            {dashboard && (
              <div className="hidden items-center gap-2 sm:flex">
                <Badge variant="info">
                  <Activity className="h-3 w-3" /> NSE: {dashboard.marketStatus}
                </Badge>
                <Badge variant={dashboard.todaysPnl >= 0 ? 'success' : 'danger'}>
                  P&amp;L: {dashboard.todaysPnl >= 0 ? '+' : ''}₹{dashboard.todaysPnl.toLocaleString('en-IN')}
                </Badge>
              </div>
            )}
          </div>

          <div className="flex items-center gap-2">
            <Button
              size="sm"
              variant={growwStatus?.connected || shoonyaStatus?.connected ? 'secondary' : 'primary'}
              onClick={() => setActiveTab('settings')}
            >
              {growwStatus?.connected
                ? `Groww: ${growwStatus.mode}`
                : shoonyaStatus?.connected
                  ? `Shoonya: ${shoonyaStatus.mode}`
                  : `Connect ${settings?.activeBroker || 'Broker'}`}
            </Button>
            <Button size="sm" variant="secondary" onClick={() => setTimeTravelOpen(true)}>
              <History className="h-3.5 w-3.5 text-sky-400" /> Time Travel Replay
            </Button>
          </div>
        </header>

        <main className="flex-1 overflow-y-auto p-5">
          {(() => {
            const symbols =
              quotes.length > 0
                ? quotes.map((q) => q.symbol)
                : (settings?.trackedSymbolsCsv || '')
                    .split(',')
                    .map((s) => s.trim())
                    .filter(Boolean);
            return (
              <>
                {activeTab === 'dashboard' && (
                  <DashboardPage
                    dashboard={dashboard}
                    paperSummary={paperSummary}
                    livePositions={livePositions}
                    quotes={quotes}
                    settings={settings}
                    shoonyaStatus={shoonyaStatus}
                    growwStatus={growwStatus}
                    symbols={symbols}
                    onRefresh={loadAll}
                  />
                )}
                {activeTab === 'intelligence' && <MarketIntelligencePage symbols={symbols} />}
                {activeTab === 'portfolio' && <PortfolioPage />}
                {activeTab === 'ledger' && <LedgerPage />}
                {activeTab === 'agents' && <AgentsPage agents={agents} services={supervisedServices} onRefresh={loadAll} />}
                {activeTab === 'sources' && <DataSourcesPage sources={dataSources} onRefresh={loadAll} />}
                {activeTab === 'console' && <LiveConsolePage events={events} />}
                {activeTab === 'scanner' && <ScannerPage quotes={quotes} onAnalyzed={loadAll} />}
                {activeTab === 'decisions' && <TradeDecisionPage decisions={decisions} />}
                {activeTab === 'orders' && <OrdersPage orders={orders} onRefresh={loadAll} />}
                {activeTab === 'learning' && <LearningPage />}
                {activeTab === 'backtesting' && <BacktestingPage symbols={symbols} settings={settings} />}
                {activeTab === 'settings' && <SettingsPage onSaved={loadAll} />}
                {activeTab === 'assistant' && <AssistantPage />}
              </>
            );
          })()}
        </main>
      </div>

      <TimeTravelModal open={timeTravelOpen} onClose={() => setTimeTravelOpen(false)} />
    </div>
  );
}
