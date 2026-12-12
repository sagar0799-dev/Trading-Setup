import {
  InteractionRequiredAuthError,
  PublicClientApplication,
  type AccountInfo,
  type AuthenticationResult,
} from '@azure/msal-browser';
import type { MicrosoftAuthConfig } from '../types/atos';

let msalInstance: PublicClientApplication | null = null;
let initializedClientId: string | null = null;

function buildScopes(config: MicrosoftAuthConfig): string[] {
  return config.scope ? [config.scope] : ['openid', 'profile', 'email'];
}

export async function initializeMsal(
  config: MicrosoftAuthConfig,
): Promise<{ account: AccountInfo | null; fromRedirect: boolean }> {
  if (!config.enabled || !config.clientId || !config.authority) {
    return { account: null, fromRedirect: false };
  }

  if (!msalInstance || initializedClientId !== config.clientId) {
    msalInstance = new PublicClientApplication({
      auth: {
        clientId: config.clientId,
        authority: config.authority,
        redirectUri: window.location.origin,
        postLogoutRedirectUri: window.location.origin,
      },
      cache: {
        cacheLocation: 'localStorage',
      },
    });
    await msalInstance.initialize();
    initializedClientId = config.clientId;
  }

  const redirectResult = await msalInstance.handleRedirectPromise();
  if (redirectResult?.account) {
    msalInstance.setActiveAccount(redirectResult.account);
    return { account: redirectResult.account, fromRedirect: true };
  }

  const existing = msalInstance.getActiveAccount() ?? msalInstance.getAllAccounts()[0] ?? null;
  if (existing) {
    msalInstance.setActiveAccount(existing);
  }
  return { account: existing, fromRedirect: false };
}

export async function acquireBearerToken(config: MicrosoftAuthConfig): Promise<string | null> {
  if (!msalInstance || !config.enabled) return null;
  const account = msalInstance.getActiveAccount() ?? msalInstance.getAllAccounts()[0];
  if (!account) return null;

  try {
    const result: AuthenticationResult = await msalInstance.acquireTokenSilent({
      scopes: buildScopes(config),
      account,
    });
    return result.accessToken || result.idToken || null;
  } catch (err) {
    if (err instanceof InteractionRequiredAuthError) {
      return null;
    }
    return null;
  }
}

export async function redirectToMicrosoftLogin(config: MicrosoftAuthConfig): Promise<void> {
  await initializeMsal(config);
  if (!msalInstance) {
    throw new Error('Microsoft authentication is not configured.');
  }
  await msalInstance.loginRedirect({
    scopes: buildScopes(config),
    prompt: 'select_account',
  });
}

export async function signOutMicrosoft(): Promise<void> {
  if (!msalInstance) return;
  const account = msalInstance.getActiveAccount() ?? msalInstance.getAllAccounts()[0];
  msalInstance.setActiveAccount(null);
  if (!account) return;

  await msalInstance.logoutRedirect({
    account,
    postLogoutRedirectUri: window.location.origin,
  });
}
