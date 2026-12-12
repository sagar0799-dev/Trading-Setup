@description('Azure region (Central India for low NSE latency, or East Asia / Southeast Asia)')
param location string = resourceGroup().location

@description('Name of the Container Apps managed environment')
param environmentName string = 'atos-free-env'

@description('Public or free-tier GitHub Container Registry image (ghcr.io/<user>/atos-backend:latest) — avoids paid Azure Container Registry ($5/mo)')
param backendImage string = 'ghcr.io/replace-with-your-user/atos-backend:latest'

@description('Static Web App region (Azure Static Web Apps Free supports: eastasia, southeastasia, centralus, eastus2, westeurope, westus2)')
param swaLocation string = 'eastasia'

@description('Optional free external PostgreSQL connection string (Neon / Supabase free tier). Leave empty to use Azure SQL Free Offer.')
@secure()
param postgresConnectionString string = ''

@description('Enable lifetime Always-Free Azure SQL Database Serverless offer (100,000 vCore-s/mo + 32 GB, AutoPause cap = INR 0)')
param enableAzureSqlFree bool = true

@description('Azure SQL Server name (globally unique)')
param sqlServerName string = 'atos-sql-${uniqueString(resourceGroup().id)}'

@description('Azure SQL Database name')
param sqlDatabaseName string = 'atos_trading'

@description('Optional persistent AES-256 encryption key for stored broker/news credentials')
@secure()
param credentialEncryptionKey string = ''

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
var useAzureSql = !usePostgres && enableAzureSqlFree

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

// Built-in Azure Managed .NET Aspire Dashboard (INR 0 extra charge; OTLP traces, metrics & logs secured by Azure RBAC)
resource aspireDashboard 'Microsoft.App/managedEnvironments/dotNetComponents@2024-10-02-preview' = {
  name: '${environmentName}-aspire'
  parent: managedEnv
  properties: {
    componentType: 'AspireDashboard'
  }
}

// Lifetime Free Azure SQL Server & Serverless Database (Entra-only auth — zero stored SQL passwords)
resource sqlServer 'Microsoft.Sql/servers@2023-05-01-preview' = if (useAzureSql) {
  name: sqlServerName
  location: location
  properties: {
    version: '12.0'
    publicNetworkAccess: 'Enabled'
    minimalTlsVersion: '1.2'
    administrators: {
      administratorType: 'ActiveDirectory'
      principalType: 'User'
      login: authAllowedEmail
      sid: authAllowedObjectId
      tenantId: subscription().tenantId
      azureADOnlyAuthentication: true
    }
  }
}

resource sqlAllowAzureServices 'Microsoft.Sql/servers/firewallRules@2023-05-01-preview' = if (useAzureSql) {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource freeSqlDatabase 'Microsoft.Sql/servers/databases@2023-05-01-preview' = if (useAzureSql) {
  parent: sqlServer
  name: sqlDatabaseName
  location: location
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 1
  }
  properties: {
    maxSizeBytes: 34359738368 // 32 GB Free Limit
    minCapacity: json('0.5')
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause' // Hard cap at 100,000 vCore-s/mo -> INR 0 bill guaranteed
  }
}

var sqlServerFqdnValue = '${sqlServerName}${environment().suffixes.sqlServerHostname}'
var azureSqlConnectionString = useAzureSql
  ? 'Server=tcp:${sqlServerFqdnValue},1433;Initial Catalog=${sqlDatabaseName};Encrypt=True;TrustServerCertificate=False;Connection Timeout=45;Authentication=Active Directory Managed Identity;'
  : ''

resource backendApiApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'atos-backend-free'
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    managedEnvironmentId: managedEnv.id
    configuration: {
      ingress: {
        external: true
        targetPort: 5000
        transport: 'http'
      }
      secrets: concat(
        useAzureSql ? [
          {
            name: 'sql-conn'
            value: azureSqlConnectionString
          }
        ] : [],
        usePostgres ? [
          {
            name: 'pg-conn'
            value: postgresConnectionString
          }
        ] : [],
        !empty(credentialEncryptionKey) ? [
          {
            name: 'cred-key'
            value: credentialEncryptionKey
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
              { name: 'UseAzureSql', value: useAzureSql ? 'true' : 'false' }
              { name: 'UsePostgres', value: usePostgres ? 'true' : 'false' }
              { name: 'Monitoring__KeepLiveTelemetryInMemory', value: 'true' }
              { name: 'Monitoring__QuoteDbFlushIntervalMinutes', value: '0' }
              { name: 'Providers__AiService__Enabled', value: 'false' }
              { name: 'Security__AllowedOrigins__0', value: 'https://${frontendSwa.properties.defaultHostname}' }
              { name: 'Auth__Microsoft__Enabled', value: authEnabled && !empty(authClientId) ? 'true' : 'false' }
              { name: 'Auth__Microsoft__TenantId', value: authTenantId }
              { name: 'Auth__Microsoft__ClientId', value: authClientId }
              { name: 'Auth__Microsoft__Scope', value: 'ATOS.Access' }
              { name: 'Auth__Microsoft__AllowedEmails__0', value: authAllowedEmail }
              { name: 'Auth__Microsoft__AllowedObjectIds__0', value: authAllowedObjectId }
            ],
            useAzureSql ? [
              { name: 'ConnectionStrings__AzureSql', secretRef: 'sql-conn' }
            ] : (usePostgres ? [
              { name: 'ConnectionStrings__PostgreSQL', secretRef: 'pg-conn' }
            ] : [
              { name: 'ConnectionStrings__Sqlite', value: 'Data Source=/tmp/atos_trading.db' }
            ]),
            !empty(credentialEncryptionKey) ? [
              { name: 'CREDENTIAL_ENCRYPTION_KEY', secretRef: 'cred-key' }
            ] : [],
            !empty(shoonyaTotpSecret) ? [
              { name: 'SHOONYA_TOTP', secretRef: 'shoonya-totp' }
            ] : []
          )
          resources: {
            // 0.25 vCPU + 0.5Gi = ~120k vCPU-s & ~241k GiB-s for NSE market hours (~134 hrs/mo) — fits inside Always Free quota!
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
output backendPrincipalId string = backendApiApp.identity.principalId
output sqlServerFqdn string = useAzureSql ? sqlServerFqdnValue : ''
output sqlDatabaseName string = useAzureSql ? sqlDatabaseName : ''
