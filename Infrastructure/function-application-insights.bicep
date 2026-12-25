@description('Location for Resources')
param location string

@description('Suffix to use for resources')
param suffix string = uniqueString(resourceGroup().id)

var logAnalyticsName = 'loganalytics-${suffix}'
var applicationInsightsName = 'ai-${suffix}'

resource logAnalyticsWorkspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    workspaceCapping: {
      // #2027: raised from 0.2 for two weeks from deployment, then set again from the measured volume.
      dailyQuotaGb: json('0.5')
    }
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