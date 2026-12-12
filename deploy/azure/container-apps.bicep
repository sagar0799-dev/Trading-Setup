param location string = resourceGroup().location
param environmentName string = 'atos-trading-env'
param acrServer string

resource managedEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentName
  location: location
}

resource aiServicesApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'atos-ai-services'
  location: location
  properties: {
    managedEnvironmentId: managedEnv.id
    configuration: {
      ingress: {
        external: false
        targetPort: 8001
      }
    }
    template: {
      containers: [
        {
          name: 'ai-services'
          image: '${acrServer}/atos-ai-services:latest'
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 2
      }
    }
  }
}

resource backendApiApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'atos-backend-api'
  location: location
  properties: {
    managedEnvironmentId: managedEnv.id
    configuration: {
      ingress: {
        external: true
        targetPort: 5000
      }
    }
    template: {
      containers: [
        {
          name: 'backend'
          image: '${acrServer}/atos-backend:latest'
          env: [
            { name: 'AI_SERVICE_URL', value: 'http://atos-ai-services:8001' }
          ]
          resources: {
            cpu: json('1.0')
            memory: '2Gi'
          }
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 3
      }
    }
  }
}
