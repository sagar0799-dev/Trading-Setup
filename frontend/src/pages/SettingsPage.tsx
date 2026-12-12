import { useEffect, useState } from 'react';
import { Link2, PlugZap, Save, Settings as SettingsIcon, Unplug } from 'lucide-react';
import { api } from '../services/api';
import type { GrowwConnectionStatus, ShoonyaConnectionStatus, SystemSettings } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

export function SettingsPage({ onSaved }: { onSaved: () => void }) {
  const [form, setForm] = useState<SystemSettings | null>(null);
  const [shoonyaStatus, setShoonyaStatus] = useState<ShoonyaConnectionStatus | null>(null);
  const [growwStatus, setGrowwStatus] = useState<GrowwConnectionStatus | null>(null);
  const [otpCode, setOtpCode] = useState('');
  const [connecting, setConnecting] = useState(false);
  const [growwConnecting, setGrowwConnecting] = useState(false);
  const [connectResult, setConnectResult] = useState<{ ok: boolean; msg: string } | null>(null);
  const [growwResult, setGrowwResult] = useState<{ ok: boolean; msg: string } | null>(null);
  const [autoEnableOnConnect, setAutoEnableOnConnect] = useState(true);
  const [savedMsg, setSavedMsg] = useState('');

  useEffect(() => {
    api.getSettings().then(setForm).catch(() => {});
    api.getShoonyaStatus().then(setShoonyaStatus).catch(() => {});
    api.getGrowwStatus().then(setGrowwStatus).catch(() => {});
  }, []);

  if (!form) return <div className="p-6 text-sm text-slate-400">Loading settings...</div>;

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    const wantedLive = !form.paperTradingMode;
    const updated = await api.updateSettings(form);
    setForm(updated);
    if (wantedLive && updated.paperTradingMode) {
      setSavedMsg(
        'Settings saved, but Paper Trading Mode remained ON: Paper Trading must complete and PASS the 5-day evaluation before Live Trading unlocks.',
      );
    } else {
      setSavedMsg('Settings saved & applied to Risk Management Engine.');
    }
    onSaved();
    setTimeout(() => setSavedMsg(''), 5500);
  };

  const handleConnectShoonya = async (forceLiveAuth: boolean) => {
    setConnecting(true);
    setConnectResult(null);
    try {
      const res = await api.connectShoonya({
        userId: form.shoonyaUserId,
        password: form.shoonyaPassword,
        vendorCode: form.shoonyaVendorCode,
        apiKey: form.shoonyaApiKey,
        totpSecret: form.shoonyaTotpSecret,
        otpCode: otpCode.trim() || undefined,
        forceLiveAuth,
        enableAutoTrading: autoEnableOnConnect,
      });
      setShoonyaStatus(res.status);
      if (typeof res.autoTradingEnabled === 'boolean') {
        setForm({ ...form, autoTradingEnabled: res.autoTradingEnabled });
      }
      setConnectResult({
        ok: res.success,
        msg: res.success && res.autoTradingEnabled
          ? `${res.message} Autonomous Buy & Sell loop is now ACTIVE (${res.paperTradingMode ? 'Paper Simulation' : 'Live Orders'}).`
          : res.message,
      });
      onSaved();
    } catch (err) {
      setConnectResult({ ok: false, msg: err instanceof Error ? err.message : 'Shoonya connection failed.' });
    } finally {
      setConnecting(false);
    }
  };

  const handleDisconnectShoonya = async () => {
    setConnecting(true);
    try {
      const status = await api.disconnectShoonya();
      setShoonyaStatus(status);
      setConnectResult({ ok: true, msg: 'Disconnected from Shoonya.' });
      onSaved();
    } finally {
      setConnecting(false);
    }
  };

  const handleConnectGroww = async () => {
    setGrowwConnecting(true);
    setGrowwResult(null);
    try {
      const res = await api.connectGroww({
        accessToken: form.growwAccessToken,
        segment: form.growwSegment || 'CASH',
      });
      setGrowwStatus(res.status);
      setGrowwResult({ ok: res.success, msg: res.message });
      if (res.success) {
        setForm({ ...form, activeBroker: 'Groww' });
      }
      onSaved();
    } catch (err) {
      setGrowwResult({ ok: false, msg: err instanceof Error ? err.message : 'Groww connection failed.' });
    } finally {
      setGrowwConnecting(false);
    }
  };

  const handleDisconnectGroww = async () => {
    setGrowwConnecting(true);
    try {
      const status = await api.disconnectGroww();
      setGrowwStatus(status);
      setGrowwResult({ ok: true, msg: 'Disconnected from Groww.' });
      onSaved();
    } finally {
      setGrowwConnecting(false);
    }
  };

  const numField = (label: string, key: keyof SystemSettings, step = '0.1') => (
    <div>
      <label className="text-xs text-slate-400">{label}</label>
      <input
        type="number"
        step={step}
        value={Number(form[key] ?? 0)}
        onChange={(e) => setForm({ ...form, [key]: Number(e.target.value) })}
        className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-slate-100"
      />
    </div>
  );

  const textField = (label: string, key: keyof SystemSettings, type = 'text', placeholder = '') => (
    <div>
      <label className="text-xs text-slate-400">{label}</label>
      <input
        type={type}
        placeholder={placeholder}
        value={String(form[key] ?? '')}
        onChange={(e) => setForm({ ...form, [key]: e.target.value })}
        className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-slate-100"
      />
    </div>
  );

  return (
    <div className="space-y-4">
      {/* Groww Trading API Connection Card */}
      <Card>
        <CardHeader className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <Link2 className="h-5 w-5 text-emerald-400" />
            <div>
              <h2 className="text-sm font-semibold text-slate-100">Connect Groww Account (Trading API v1)</h2>
              <p className="text-xs text-slate-400">
                Pre-wired for api.groww.in/v1 — paste your Groww Access Token here as soon as your API approval arrives
              </p>
            </div>
          </div>
          <Badge variant={growwStatus?.connected ? 'success' : 'muted'}>
            {growwStatus?.connected
              ? `Connected (${growwStatus.mode} • ${growwStatus.segment})`
              : 'Waiting for Groww Token'}
          </Badge>
        </CardHeader>
        <CardContent className="space-y-4">
          {growwResult && (
            <div
              className={`rounded-lg border px-3 py-2 text-xs ${
                growwResult.ok
                  ? 'border-emerald-500/30 bg-emerald-500/10 text-emerald-400'
                  : 'border-rose-500/30 bg-rose-500/10 text-rose-400'
              }`}
            >
              {growwResult.msg}
            </div>
          )}

          <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
            <div className="md:col-span-2">
              {textField('Groww API Access Token (Bearer)', 'growwAccessToken', 'password', 'Paste Groww Access Token from Groww Cloud API portal')}
            </div>
            <div>
              <label className="text-xs text-slate-400">Market Segment</label>
              <select
                value={form.growwSegment || 'CASH'}
                onChange={(e) => setForm({ ...form, growwSegment: e.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-slate-100"
              >
                <option value="CASH">CASH (NSE/BSE Equity)</option>
                <option value="FNO">FNO (Futures &amp; Options)</option>
              </select>
            </div>
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-slate-800 bg-slate-900/50 px-3 py-2 text-xs">
            <label className="flex items-center gap-2 text-slate-200">
              <input
                type="checkbox"
                checked={autoEnableOnConnect}
                onChange={(e) => setAutoEnableOnConnect(e.target.checked)}
                className="accent-sky-400"
              />
              Auto-enable Autonomous Buy &amp; Sell Agent on Connect
            </label>
            <div className="flex items-center gap-2">
              <Badge variant={form.autoTradingEnabled ? 'success' : 'warn'}>
                Auto-Trading: {form.autoTradingEnabled ? 'ACTIVE' : 'PAUSED'}
              </Badge>
              <Button
                type="button"
                size="sm"
                variant={form.autoTradingEnabled ? 'secondary' : 'primary'}
                onClick={async () => {
                  const res = await api.toggleAutoTrading(!form.autoTradingEnabled);
                  setForm({ ...form, autoTradingEnabled: res.autoTradingEnabled });
                  onSaved();
                }}
              >
                {form.autoTradingEnabled ? 'Pause Auto-Trading' : 'Enable Auto-Trading Now'}
              </Button>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <Button type="button" onClick={handleConnectGroww} disabled={growwConnecting}>
              <PlugZap className="h-4 w-4" /> {growwConnecting ? 'Verifying Token...' : 'Connect Live Groww'}
            </Button>
            {growwStatus?.connected && (
              <Button type="button" variant="danger" onClick={handleDisconnectGroww} disabled={growwConnecting}>
                <Unplug className="h-4 w-4" /> Disconnect Groww
              </Button>
            )}
          </div>
        </CardContent>
      </Card>

      {/* Shoonya Broker Account Connection Card */}
      <Card>
        <CardHeader className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <Link2 className="h-5 w-5 text-sky-400" />
            <div>
              <h2 className="text-sm font-semibold text-slate-100">Connect Shoonya Account (NorenRestApi)</h2>
              <p className="text-xs text-slate-400">
                Enter your Shoonya User ID, Password, Vendor Code, API Key, and TOTP Secret (or current 6-digit OTP)
              </p>
            </div>
          </div>
          <Badge
            variant={
              shoonyaStatus?.connected
                ? shoonyaStatus.mode === 'Live'
                  ? 'success'
                  : 'info'
                : 'muted'
            }
          >
            {shoonyaStatus?.connected
              ? `Connected (${shoonyaStatus.mode}${shoonyaStatus.userId ? ` • ${shoonyaStatus.userId}` : ''})`
              : 'Disconnected'}
          </Badge>
        </CardHeader>
        <CardContent className="space-y-4">
          {connectResult && (
            <div
              className={`rounded-lg border px-3 py-2 text-xs ${
                connectResult.ok
                  ? 'border-emerald-500/30 bg-emerald-500/10 text-emerald-400'
                  : 'border-rose-500/30 bg-rose-500/10 text-rose-400'
              }`}
            >
              {connectResult.msg}
            </div>
          )}

          <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
            {textField('Shoonya User ID (uid)', 'shoonyaUserId', 'text', 'e.g. FA12345')}
            {textField('Shoonya Login Password', 'shoonyaPassword', 'password', 'Your Shoonya login password')}
            {textField('Vendor Code (vc)', 'shoonyaVendorCode', 'text', 'e.g. FA12345_U')}
            {textField('Shoonya API Key / Secret', 'shoonyaApiKey', 'password', 'API Secret from Shoonya Prism')}
            {textField('TOTP Secret Key (Base32, optional if entering OTP)', 'shoonyaTotpSecret', 'password', 'Base32 secret from 2FA setup')}
            <div>
              <label className="text-xs text-slate-400">Or 6-Digit OTP / Authenticator Code</label>
              <input
                type="text"
                maxLength={6}
                placeholder="123456"
                value={otpCode}
                onChange={(e) => setOtpCode(e.target.value)}
                className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 font-mono text-xs text-slate-100"
              />
            </div>
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-slate-800 bg-slate-900/50 px-3 py-2 text-xs">
            <label className="flex items-center gap-2 text-slate-200">
              <input
                type="checkbox"
                checked={autoEnableOnConnect}
                onChange={(e) => setAutoEnableOnConnect(e.target.checked)}
                className="accent-sky-400"
              />
              Auto-enable Autonomous Buy &amp; Sell Agent on Connect
            </label>
            <div className="flex items-center gap-2">
              <Badge variant={form.autoTradingEnabled ? 'success' : 'warn'}>
                Auto-Trading: {form.autoTradingEnabled ? 'ACTIVE' : 'PAUSED'}
              </Badge>
              <Button
                type="button"
                size="sm"
                variant={form.autoTradingEnabled ? 'secondary' : 'primary'}
                onClick={async () => {
                  const res = await api.toggleAutoTrading(!form.autoTradingEnabled);
                  setForm({ ...form, autoTradingEnabled: res.autoTradingEnabled });
                  onSaved();
                }}
              >
                {form.autoTradingEnabled ? 'Pause Auto-Trading' : 'Enable Auto-Trading Now'}
              </Button>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <Button type="button" onClick={() => handleConnectShoonya(true)} disabled={connecting}>
              <PlugZap className="h-4 w-4" /> {connecting ? 'Authenticating...' : 'Connect Live Shoonya'}
            </Button>
            <Button type="button" variant="secondary" onClick={() => handleConnectShoonya(false)} disabled={connecting}>
              Connect Paper Gateway
            </Button>
            {shoonyaStatus?.connected && (
              <Button type="button" variant="danger" onClick={handleDisconnectShoonya} disabled={connecting}>
                <Unplug className="h-4 w-4" /> Disconnect
              </Button>
            )}
          </div>
        </CardContent>
      </Card>

      {/* System, Risk & Data Feed Keys */}
      <form onSubmit={handleSave} className="space-y-4">
        <Card>
          <CardHeader className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <SettingsIcon className="h-5 w-5 text-sky-400" />
              <div>
                <h2 className="text-sm font-semibold text-slate-100">Risk Limits, Strategy &amp; Data Provider Keys</h2>
                <p className="text-xs text-slate-400">Non-bypassable risk rules, AI model settings, and news API keys</p>
              </div>
            </div>
            <Button type="submit">
              <Save className="h-4 w-4" /> Save Configuration
            </Button>
          </CardHeader>
          <CardContent className="space-y-5">
            {savedMsg && (
              <div className="rounded-lg border border-emerald-500/30 bg-emerald-500/10 px-3 py-2 text-xs text-emerald-400">
                {savedMsg}
              </div>
            )}

            <div>
              <h3 className="mb-2 text-xs font-semibold uppercase tracking-wider text-sky-400">Risk Management &amp; Capital Preservation</h3>
              <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
                {numField('Total Capital (INR)', 'totalCapital', '1000')}
                {numField('Max Daily Loss (%)', 'maxDailyLossPercent', '0.1')}
                {numField('Min Daily Target (%)', 'minDailyTargetPercent', '0.1')}
                {numField('Max Daily Target (%)', 'maxDailyTargetPercent', '0.1')}
                {numField('Max Risk / Trade (%)', 'maxRiskPerTradePercent', '0.1')}
                {numField('Min Risk/Reward Ratio', 'minRiskRewardRatio', '0.1')}
                {numField('Max Simultaneous Trades', 'maxSimultaneousTrades', '1')}
                {numField('AI Confidence Threshold (%)', 'confidenceThreshold', '1')}
              </div>
            </div>

            <div>
              <h3 className="mb-2 text-xs font-semibold uppercase tracking-wider text-sky-400">Strategy, AI Models &amp; Trading Hours</h3>
              <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
                {textField('Active Strategy', 'activeStrategy')}
                <div>
                  <label className="text-xs text-slate-400">Active Execution Broker</label>
                  <select
                    value={form.activeBroker || 'Shoonya'}
                    onChange={(e) => setForm({ ...form, activeBroker: e.target.value })}
                    className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-slate-100"
                  >
                    <option value="Shoonya">Shoonya (NorenRestApi)</option>
                    <option value="Groww">Groww (Trading API v1)</option>
                  </select>
                </div>
                {textField('LLM Provider', 'llmProvider')}
                {textField('LLM Model', 'llmModel')}
                {textField('Trading Start (IST)', 'tradingStartIst')}
                {textField('Trading End (IST)', 'tradingEndIst')}
                {textField('Tracked Symbols (CSV)', 'trackedSymbolsCsv')}
                <label className="flex items-center gap-2 pt-5 text-xs text-slate-200">
                  <input
                    type="checkbox"
                    checked={form.paperTradingMode}
                    onChange={(e) => setForm({ ...form, paperTradingMode: e.target.checked })}
                    className="accent-sky-400"
                  />
                  Paper Trading Mode (Safe Simulation)
                </label>
                <label className="flex items-center gap-2 pt-5 text-xs text-slate-200">
                  <input
                    type="checkbox"
                    checked={form.autoTradingEnabled}
                    onChange={(e) => setForm({ ...form, autoTradingEnabled: e.target.checked })}
                    className="accent-sky-400"
                  />
                  Autonomous Execution Enabled
                </label>
                <label className="col-span-2 flex items-center gap-2 pt-2 text-xs text-slate-200">
                  <input
                    type="checkbox"
                    checked={form.autoDailyPaperSchedule ?? true}
                    onChange={(e) => setForm({ ...form, autoDailyPaperSchedule: e.target.checked })}
                    className="accent-sky-400"
                  />
                  Auto-Start Daily Paper Trading &amp; AI Learning ({form.tradingStartIst || '10:00'}–{form.tradingEndIst || '15:00'} IST Mon–Fri once Broker Creds Saved)
                </label>
              </div>
            </div>

            <div>
              <h3 className="mb-2 text-xs font-semibold uppercase tracking-wider text-sky-400">News &amp; Webhook Keys</h3>
              <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
                {textField('NewsAPI Key', 'newsApiKey', 'password')}
                {textField('GNews API Key', 'gNewsApiKey', 'password')}
                {textField('Notification Webhook URL', 'notificationWebhookUrl')}
              </div>
            </div>
          </CardContent>
        </Card>
      </form>
    </div>
  );
}
