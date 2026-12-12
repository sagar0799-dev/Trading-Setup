# Shoonya API Setup Guide

ATOS integrates with Finvasia's **Shoonya NorenRestApi** (`https://api.shoonya.com/NorenWClientTP/`) in `ATOS.Infrastructure/Services/ShoonyaClient.cs`.

## Paper Trading vs Live Execution

By default, `PaperTradingMode` is `true` so you can safely test every AI agent, risk gate, and Shoonya payload without risking real capital. Every paper order generates authentic NorenRestApi JSON request/response payloads visible in the **Orders** page.

## Enabling Live Shoonya Execution

1. Obtain your Shoonya API Key, Vendor Code, and TOTP secret from the Shoonya Prism/API portal.
2. Open **Settings** in the ATOS UI (or set environment variables in `deploy/.env`):
   - `ShoonyaUserId`
   - `ShoonyaVendorCode`
   - `ShoonyaApiKey`
   - `SHOONYA_TOTP` (current 6-digit TOTP code)
3. Uncheck **Paper Trading Mode** and click **Save Configuration**.
4. Verify `Shoonya Connected (Live)` appears in the **Live Event Console**.

> **Safety Notice**: Even in Live mode, the **RiskManagementEngine** cannot be bypassed. Orders exceeding the 1% daily loss limit, 3–4% daily target lock, minimum R:R ratio, or triggered Kill Switch are strictly rejected before reaching Shoonya.
