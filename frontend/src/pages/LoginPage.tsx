import { useState } from 'react';
import { LockKeyhole, ShieldCheck, Cpu, CheckCircle2, AlertTriangle } from 'lucide-react';
import type { MicrosoftAuthConfig } from '../types/atos';
import { Badge, Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

function MicrosoftLogo() {
  return (
    <svg className="h-4 w-4 shrink-0" viewBox="0 0 21 21" aria-hidden="true">
      <rect x="1" y="1" width="9" height="9" fill="#f25022" />
      <rect x="11" y="1" width="9" height="9" fill="#7fba00" />
      <rect x="1" y="11" width="9" height="9" fill="#00a4ef" />
      <rect x="11" y="11" width="9" height="9" fill="#ffb900" />
    </svg>
  );
}

export function LoginPage({
  authConfig,
  error,
  onSignIn,
}: {
  authConfig: MicrosoftAuthConfig | null;
  error: string;
  onSignIn: () => Promise<void>;
}) {
  const [signingIn, setSigningIn] = useState(false);

  const handleClick = async () => {
    setSigningIn(true);
    try {
      await onSignIn();
    } finally {
      setSigningIn(false);
    }
  };

  return (
    <div className="flex min-h-screen items-center justify-center bg-[#090d16] p-4 text-slate-100">
      <div className="w-full max-w-md space-y-4">
        <div className="flex flex-col items-center text-center">
          <div className="mb-3 flex h-12 w-12 items-center justify-center rounded-xl bg-sky-500/15 text-sky-400 border border-sky-500/30">
            <Cpu className="h-6 w-6" />
          </div>
          <h1 className="text-xl font-bold tracking-wide text-slate-100">ATOS OS</h1>
          <p className="text-xs uppercase tracking-widest text-slate-400">
            Institutional AI Trading Operating System
          </p>
        </div>

        <Card>
          <CardHeader className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <LockKeyhole className="h-4 w-4 text-sky-400" />
              <span className="text-sm font-semibold text-slate-100">Microsoft Authentication</span>
            </div>
            <Badge variant="info">Entra ID PKCE</Badge>
          </CardHeader>
          <CardContent className="space-y-4">
            <p className="text-xs leading-relaxed text-slate-300">
              Sign in with your authorized Microsoft account to access live NSE/BSE feeds, AI trade signals,
              paper/live portfolio execution, and broker settings.
            </p>

            {error && (
              <div className="flex items-start gap-2 rounded-lg border border-rose-500/40 bg-rose-500/10 p-3 text-xs text-rose-300">
                <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-rose-400" />
                <span>{error}</span>
              </div>
            )}

            <Button
              type="button"
              onClick={handleClick}
              disabled={signingIn || !authConfig?.clientId}
              className="w-full justify-center py-2.5 text-sm font-semibold"
            >
              <MicrosoftLogo />
              <span>{signingIn ? 'Authenticating with Microsoft...' : 'Sign in with Microsoft'}</span>
            </Button>

            <div className="space-y-2 rounded-lg border border-slate-800 bg-slate-900/60 p-3 text-[11px] text-slate-400">
              <div className="flex items-center gap-2 text-slate-300">
                <ShieldCheck className="h-3.5 w-3.5 text-emerald-400" />
                <span>Security &amp; Access Controls</span>
              </div>
              <div className="flex items-center gap-1.5">
                <CheckCircle2 className="h-3 w-3 text-sky-400" />
                <span>Single-Tenant OAuth2 + PKCE JWT Bearer Validation</span>
              </div>
              <div className="flex items-center gap-1.5">
                <CheckCircle2 className="h-3 w-3 text-sky-400" />
                <span>Operator Allowlist Enforced on Every API &amp; SignalR Call</span>
              </div>
              {authConfig && (
                <div className="pt-1 font-mono text-[10px] text-slate-500">
                  Tenant: {authConfig.tenantId || 'Not configured'}
                </div>
              )}
            </div>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
