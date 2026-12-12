# Deploying ATOS on Azure Without Generating a Bill (Free Account Guide)

> **Important Warning About [deploy/azure/container-apps.bicep](file:///c:/Users/Sagar%20vyavhare/Trading/deploy/azure/container-apps.bicep)**  
> Do **not** use the standard `container-apps.bicep` on a Free Account after your 30-day credit expires:
> - It requires **Azure Container Registry (`acrServer`)**, which has **no free tier** (~$5/month).
> - It keeps 2 containers running 24/7 (`1.5 vCPU` × 2,592,000s = **3.88M vCPU-seconds/month**), which far exceeds Azure Container Apps' Always-Free quota (**180,000 vCPU-s** / **360,000 GiB-s** per month).

Instead, choose one of the two **bill-safe** options below depending on how you want to run ATOS.

---

## Option 1 (Recommended — Permanently Free): Static Web Apps + Scale-to-Zero Container App

Uses **Always-Free** Azure SKUs only (no 12-month expiry):

| Component | Azure / External Service | Cost |
| :--- | :--- | :--- |
| **Frontend UI** | **Azure Static Web Apps (Free SKU)** — 100 GB/mo bandwidth, hard-capped on overage | **₹0 / $0 (Always Free)** |
| **Backend API** | **Azure Container Apps (`0.25 vCPU`, `0.5 GiB`, `minReplicas: 0`)** — Always-Free grant: `180,000 vCPU-s` & `360,000 GiB-s` / month | **₹0 / $0** if kept under ~148 hrs/mo (market hours) |
| **Container Registry** | **GitHub Container Registry (`ghcr.io`)** instead of Azure Container Registry | **₹0 / $0** |
| **Database** | Optional free **Neon / Supabase PostgreSQL** (via `UsePostgres=true`), or `/tmp/atos_trading.db` SQLite | **₹0 / $0** |
| **Telemetry / Logs** | `appLogsConfiguration.destination = 'none'` (avoids Log Analytics >5 GB/mo bill) | **₹0 / $0** |

### Why Market-Hours Usage Stays Within the Always-Free Quota
- `0.25 vCPU` running during NSE hours only (e.g. `09:00–15:45 IST`, 22 trading days ≈ **148 hrs/month**):
  - Compute: `0.25 × 148 × 3600 = 133,200 vCPU-s` (**under** 180,000 Always-Free limit)
  - Memory: `0.5 × 148 × 3600 = 266,400 GiB-s` (**under** 360,000 Always-Free limit)
- Leaving `minReplicas: 0` ensures Azure scales the container to zero at night and on weekends (consuming `0 vCPU-s`).
- If you need the autonomous background scanner running continuously during market hours (`09:15–15:15 IST`), keep a lightweight external uptime ping (e.g. every 5 minutes during IST `09:05–15:35` Mon–Fri from GitHub Actions / UptimeRobot) hitting `/health`, and let it sleep all night & weekends!

### Deploy Steps (Option 1)
1. Build and push `backend/Dockerfile` to `ghcr.io/<your-github-user>/atos-backend:latest` (make package public or provide pull token).
2. Run [deploy-free-azure.ps1](file:///c:/Users/Sagar%20vyavhare/Trading/deploy/azure/deploy-free-azure.ps1):
   ```powershell
   az login
   .\deploy\azure\deploy-free-azure.ps1 -BackendImage "ghcr.io/<your-user>/atos-backend:latest" -AlertEmail "you@example.com"
   ```
3. Build & deploy the frontend using the printed `Backend URL`:
   ```powershell
   cd frontend
   $env:VITE_API_URL="https://<your-backend-fqdn>"
   npm run build
   # Deploy dist/ via Azure Static Web Apps CLI (`az staticwebapp secrets list` for token)
   ```

---

## Option 2 (12-Month Free Account): `B1s` Ubuntu Linux VM + `docker-compose.free.yml`

If you are within the **first 12 months** of your Azure Free Account (`750 hours/month` of `Standard_B1s` Linux VM):

### Hidden Cost Traps to Avoid on `B1s`!
1. **Use Ubuntu Linux ONLY** — Windows Server VMs charge OS licensing fees immediately.
2. **Watch the Public IP Fee (`~$3.65/month`)**: Azure charges hourly for **Standard Public IPs** (and charges even while the VM is stopped!).
   - To pay literally **₹0.00**, create the `B1s` VM **without a Public IP** (`--public-ip-address ""`) and expose port `80` via a free **Cloudflare Tunnel (`cloudflared`)** or **Tailscale**.
3. **Add 2 GB Swap + Use [docker-compose.free.yml](file:///c:/Users/Sagar%20vyavhare/Trading/deploy/docker-compose.free.yml)** (SQLite + In-Memory Cache instead of Postgres/Redis so all 3 containers fit comfortably inside `1 GiB` RAM):
   ```bash
   sudo fallocate -l 2G /swapfile && sudo chmod 600 /swapfile && sudo mkswap /swapfile && sudo swapon /swapfile
   docker compose -f deploy/docker-compose.free.yml up -d --build
   ```
4. **Stay inside the 64 GB P6 SSD disk limit** and delete any leftover disks/NICs/IPs if you ever remove the VM.

---

## Mandatory Wallet-Protection Checklist
1. Open **Azure Portal → Cost Management + Billing → Budgets** and set a **$1 Monthly Budget Alert**.
2. Keep `UsePostgres=false` (SQLite) or a free external Neon/Supabase Postgres — **never** provision Azure Database for PostgreSQL or Azure Cache for Redis on a free account.
3. Verify **Cost Analysis** 48 hours after deployment to confirm active daily cost is `$0.00`.
