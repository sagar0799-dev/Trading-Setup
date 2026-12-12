param(
    [Parameter(Mandatory = $true)]
    [string]$BackendImage, # e.g. ghcr.io/<your-github-user>/atos-backend:latest

    [string]$ResourceGroup = "atos-free-rg",
    [string]$Location = "centralindia",
    [string]$SwaLocation = "eastasia",
    [string]$PostgresConnectionString = "",
    [string]$AlertEmail = ""
)

$ErrorActionPreference = "Stop"

Write-Host "1. Creating Resource Group '$ResourceGroup' in '$Location'..." -ForegroundColor Cyan
az group create --name $ResourceGroup --location $Location | Out-Null

Write-Host "2. Deploying Always-Free Azure Static Web App + Scale-to-Zero Container App (no paid ACR/DB/Logs)..." -ForegroundColor Cyan
$deployJson = az deployment group create `
    --resource-group $ResourceGroup `
    --template-file "$PSScriptRoot\free-tier-container-apps.bicep" `
    --parameters backendImage="$BackendImage" swaLocation="$SwaLocation" postgresConnectionString="$PostgresConnectionString" `
    --output json | ConvertFrom-Json

$backendUrl = $deployJson.properties.outputs.backendUrl.value
$frontendUrl = $deployJson.properties.outputs.frontendUrl.value

Write-Host "Backend URL : $backendUrl" -ForegroundColor Green
Write-Host "Frontend URL: $frontendUrl" -ForegroundColor Green

if (-not [string]::IsNullOrWhiteSpace($AlertEmail)) {
    Write-Host "3. Creating a `$1 monthly safety budget alert for '$AlertEmail'..." -ForegroundColor Cyan
    $startDate = (Get-Date -Day 1).ToString("yyyy-MM-ddT00:00:00Z")
    $subId = az account show --query id -o tsv
    $tmpBudget = [System.IO.Path]::GetTempFileName()
    @"
{
  "properties": {
    "category": "Cost",
    "amount": 1,
    "timeGrain": "Monthly",
    "timePeriod": {
      "startDate": "$startDate",
      "endDate": "2030-12-31T00:00:00Z"
    },
    "notifications": {
      "Actual_80_Percent": {
        "enabled": true,
        "operator": "GreaterThan",
        "threshold": 80,
        "contactEmails": ["$AlertEmail"],
        "thresholdType": "Actual"
      }
    }
  }
}
"@ | Set-Content -Path $tmpBudget -Encoding utf8
    az rest --method put `
        --uri "https://management.azure.com/subscriptions/$subId/providers/Microsoft.Consumption/budgets/atos-zero-bill-guard?api-version=2023-11-01" `
        --body "@$tmpBudget" | Out-Null
    Remove-Item $tmpBudget -Force
    Write-Host "Budget alert created (`$1 threshold -> $AlertEmail)." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "NEXT: Build & deploy frontend with VITE_API_URL=$backendUrl to Azure Static Web Apps ('atos-frontend-free'):" -ForegroundColor White
Write-Host "  cd frontend; `$env:VITE_API_URL='$backendUrl'; npm run build" -ForegroundColor Gray
Write-Host "  npx @azure/static-web-apps-cli deploy ./dist --deployment-token <SWA_TOKEN> --env production" -ForegroundColor Gray
