targetScope = 'resourceGroup'

@description('Region of a new Web App and identity. The region of existing resources is kept by the installation script.')
param location string = resourceGroup().location

@description('test or prod: written into the tags')
param environmentName string

@description('Existing Linux App Service Plan shared with the bot')
param appServicePlanName string

param webAppName string

@description('User-assigned identity of the server: it is registered as a federated credential of the sign-in application')
param managedIdentityName string

var tags = {
  application: 'garage-calendar-mcp'
  environment: environmentName
}

resource plan 'Microsoft.Web/serverfarms@2024-04-01' existing = {
  name: appServicePlanName
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: managedIdentityName
  location: location
  tags: tags
}

// Settings are not set here: the settings script sets them, so a new deployment of the template keeps them
resource webApp 'Microsoft.Web/sites@2024-04-01' = {
  name: webAppName
  location: location
  kind: 'app,linux'
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    publicNetworkAccess: 'Enabled'
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      alwaysOn: true
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      http20Enabled: true
      healthCheckPath: '/health'
    }
  }
}

output webAppName string = webApp.name
output webAppHostName string = webApp.properties.defaultHostName
output identityClientId string = identity.properties.clientId
output identityPrincipalId string = identity.properties.principalId
