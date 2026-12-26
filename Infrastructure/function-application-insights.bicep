@description('Location for Resources')
param location string

@description('Suffix to use for resources')
param suffix string = uniqueString(resourceGroup().id)

var logAnalyticsName = 'loganalytics-${suffix}'
var applicationInsightsName = 'ai-${suffix}'

var logAnalyticsProperties = {
  sku: {
    name: 'PerGB2018'
  }
  retentionInDays: 30
  workspaceCapping: {
    dailyQuotaGb: json('0.2')
  }
}

resource logAnalyticsWorkspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  properties: logAnalyticsProperties
}

// A module, because the transformation rule needs the workspace to exist before the workspace can point at it.
module logAnalyticsWorkspaceTransforms 'log-analytics-workspace-transforms.bicep' = {
  name: 'log-analytics-workspace-transforms'
  params: {
    location: location
    workspaceName: logAnalyticsWorkspace.name
    workspaceProperties: logAnalyticsProperties
  }
}

resource applicationInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: applicationInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalyticsWorkspace.id
  }
}

output connectionString string = applicationInsights.properties.ConnectionString