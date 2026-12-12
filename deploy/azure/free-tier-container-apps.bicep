@description('Azure region (Central India for low NSE latency, or East Asia / Southeast Asia)')
param location string = resourceGroup().location

@description('Name of the Container Apps managed environment')
param environmentName string = 'atos-free-env'

@description('Public or free-tier GitHub Container Registry image (ghcr.io/<user>/atos-backend:latest) — avoids paid Azure Container Registry ($5/mo)')
param backendImage string = 'ghcr.io/replace-with-your-user/atos-backend:latest'

@description('Static Web App region (Azure Static Web Apps Free supports: eastasia, southeastasia, centralus, eastus2, westeurope, westus2)')
param swaLocation string = 'eastasia'

@description('Optional free external PostgreSQL connection string (Neon / Supabase free tier) for persistence across scale-to-zero restarts. Leave empty to use local SQLite.')
@secure()
param postgresConnectionString string = ''

@description('Optional Shoonya TOTP secret if using automated live login')
@secure()
param shoonyaTotpSecret string = ''

@description('Enable Microsoft Entra ID authentication on ATOS API and Web UI')
param authEnabled bool = true

@description('Microsoft Entra ID Tenant ID')
param authTenantId string = '8e4f6933-48a1-420c-8da8-582b76a258fc'

@description('Microsoft Entra ID Application (Client) ID')
param authClientId string = 'd9206eaa-04e5-440d-a63c-badfaa6d3925'

@description('Authorized Microsoft operator email')
param authAllowedEmail string = 'sagar.vyavhare0799@gmail.com'

@description('Authorized Microsoft Entra Object ID')
param authAllowedObjectId string = '21df428c-f65b-471e-87dd-4dc56aff7bc5'

var usePostgres = !empty(postgresConnectionString)

// Always Free Static Web App for React Dashboard (100 GB/mo bandwidth, hard-capped on Free SKU — never bills overages)
resource frontendSwa 'Microsoft.Web/staticSites@2023-12-01' = {
  name: 'atos-frontend-free'
  location: swaLocation
  sku: {
    name: 'Free'
    tier: 'Free'
  }
  properties: {}
}

// Consumption-only Container Apps Environment (uses Always-Free 180,000 vCPU-s & 360,000 GiB-s monthly grant)
// Omit appLogsConfiguration so no Log Analytics workspace is provisioned (avoids ingestion charges above 5 GB/mo).
resource managedEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentName
  location: location
  properties: {}
}

// Built-in Azure Managed .NET Aspire Dashboard (₹0 extra charge; OTLP traces, metrics & logs secured by Azure RBAC)
resource aspireDashboard 'Microsoft.App/managedEnvironments/dotNetComponents@2024-10-02-preview' = {
  name: '${environmentName}-aspire'
  parent: managedEnv
  properties: {
    componentType: 'AspireDashboard'
  }
}

resource backendApiApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'atos-backend-free'
  location: location
  properties: {
    managedEnvironmentId: managedEnv.id
    configuration: {
      ingress: {
        external: true
        targetPort: 5000
        transport: 'http'
      }
      secrets: concat(
        usePostgres ? [
          {
            name: 'pg-conn'
            value: postgresConnectionString
          }
        ] : [],
        !empty(shoonyaTotpSecret) ? [
          {
            name: 'shoonya-totp'
            value: shoonyaTotpSecret
          }
        ] : []
      )
    }
    template: {
      containers: [
        {
          name: 'backend'
          image: backendImage
          env: concat(
            [
              { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
              { name: 'ASPNETCORE_URLS', value: 'http://+:5000' }
              { name: 'UsePostgres', value: usePostgres ? 'true' : 'false' }
              { name: 'Providers__AiService__Enabled', value: 'false' }
              { name: 'Security__AllowedOrigins__0', value: 'https://${frontendSwa.properties.defaultHostname}' }
              { name: 'Auth__Microsoft__Enabled', value: authEnabled && !empty(authClientId) ? 'true' : 'false' }
              { name: 'Auth__Microsoft__TenantId', value: authTenantId }
              { name: 'Auth__Microsoft__ClientId', value: authClientId }
              { name: 'Auth__Microsoft__Scope', value: 'ATOS.Access' }
              { name: 'Auth__Microsoft__AllowedEmails__0', value: authAllowedEmail }
              { name: 'Auth__Microsoft__AllowedObjectIds__0', value: authAllowedObjectId }
            ],
            usePostgres ? [
              { name: 'ConnectionStrings__PostgreSQL', secretRef: 'pg-conn' }
            ] : [
              { name: 'ConnectionStrings__Sqlite', value: 'Data Source=/tmp/atos_trading.db' }
            ],
            !empty(shoonyaTotpSecret) ? [
              { name: 'SHOONYA_TOTP', secretRef: 'shoonya-totp' }
            ] : []
          )
          resources: {
            // 0.25 vCPU + 0.5Gi = ~133k vCPU-s & ~266k GiB-s for NSE market hours (~148 hrs/mo) — fits inside Always Free quota!
            cpu: json('0.25')
            memory: '0.5Gi'
          }
        }
      ]
      scale: {
        // Scales to zero when idle so you NEVER burn vCPU-seconds 24/7
        minReplicas: 0
        maxReplicas: 1
        rules: [
          {
            name: 'http-scaling'
            http: {
              metadata: {
                concurrentRequests: '20'
              }
            }
          }
        ]
      }
    }
  }
}

output backendUrl string = 'https://${backendApiApp.properties.configuration.ingress.fqdn}'
output frontendUrl string = 'https://${frontendSwa.properties.defaultHostname}'
