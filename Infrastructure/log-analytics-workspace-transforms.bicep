// The workspace transformation data collection rule (#2115). The Functions host process sends runtime metrics and
// process counters that no app setting or host.json level turns off, so they are dropped here, before ingestion.
// Dropped data does not count against the daily cap. A workspace can have only one such rule.

@description('Location of the workspace')
param location string

@description('Name of the existing Log Analytics workspace')
param workspaceName string

@description('The workspace properties set by the caller, kept when the rule is attached')
param workspaceProperties object

resource workspaceTransforms 'Microsoft.Insights/dataCollectionRules@2023-03-11' = {
  name: 'dcr-${workspaceName}'
  location: location
  kind: 'WorkspaceTransforms'
  properties: {
    destinations: {
      logAnalytics: [
        {
          name: 'workspace'
          workspaceResourceId: resourceId('Microsoft.OperationalInsights/workspaces', workspaceName)
        }
      ]
    }
    dataFlows: [
      {
        streams: [ 'Microsoft-Table-AppMetrics' ]
        destinations: [ 'workspace' ]
        transformKql: 'source | where Name !startswith "dotnet." | where Name !startswith "process." | where Name !startswith "kestrel." | where Name !startswith "aspnetcore." | where Name !startswith "http."'
      }
      {
        streams: [ 'Microsoft-Table-AppPerformanceCounters' ]
        destinations: [ 'workspace' ]
        transformKql: 'source | where Category != "Process"'
      }
    ]
  }
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: workspaceName
  location: location
  properties: union(workspaceProperties, {
    defaultDataCollectionRuleResourceId: workspaceTransforms.id
  })
}
