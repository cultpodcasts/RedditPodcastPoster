# App Insights gaps and the daily cap (#2027)

Repo-side analysis. Nothing here was read from Azure, so the cause is **likely, not confirmed**.

## Likely cause

`Infrastructure/function-application-insights.bicep` caps the Log Analytics workspace (`PerGB2018`, 30 days retention) at `dailyQuotaGb` **0.2**. When a workspace reaches its cap, ingestion stops until the workspace's reset hour. That matches a gap of several hours ending at about the same time each day. While it is stopped, errors are lost and the alerts in `functions.bicep`, which query this workspace, cannot see anything (the hourly indexer miss alert may fire although the run happened).

## What is sent

| Signal | Sampling | Set by |
|---|---|---|
| Requests and dependencies | 25% | `APPLICATIONINSIGHTS_SAMPLING_PERCENTAGE` (`functions.bicep`), read by `Cloud/Azure/HostStartupSettings.cs` |
| Logs and exceptions | **none: every line** | `AzureMonitorExporterPolicy.EnableTraceBasedLogsSampler = false`, so an error is never sampled away (the 2026-10-04 SubmitUrl 500) |
| Metrics | n/a | The worker drops the noisiest runtime metrics (`OpenTelemetryConfiguration.cs`). The workspace drops the runtime metrics and process counters the Functions host sends (`log-analytics-workspace-transforms.bicep`, #2115) |

- Log levels are Warning, except these categories at Information: `Api`, `Indexer`, `Discovery`, `RedditPodcastPoster.EpisodeLookup`, `...PodcastServices.Merging`, `...PodcastServices.YouTube.CandidatePreference`, `...Heroes`.
- Levels are set in code (`Cloud/Azure/ApplicationLogLevels.cs`), added after configuration. By .NET's filter rules the later rule for the same category wins, so changing a `Logging__LogLevel__*` app setting for one of those categories would not change the worker's level. Not tested against a running app.
- The api memory probe (#1949, on since #2047) writes two Warning records per probed HTTP request. Both are kept (#2115): a request killed before it ends still leaves its start line.
- The api discovery routes write their request line at Debug, and the Api and Discovery hosts keep `Host.Startup` lines from Warning (#2115). The Indexer host keeps them, for the queries in `indexing-app-insights-queries.md`.
- The temporary Cosmos diagnostics export is off by default (`cosmos-db-diagnostics.bicep`). An incremental deployment does not delete an existing diagnostic setting: `scripts/disable-cosmos-diagnostics.ps1` does.
- The Legacy `Logging__ApplicationInsights__SamplingSettings__*` settings have no effect in OpenTelemetry mode.
- The repo cannot say how much each source sends.

## Alert when the cap is reached

`functions.bicep` emails the alerts action group when the workspace stops collecting for the day (#2125). It reads the over-quota record in `_LogOperation`, checks every 15 minutes and sends at most one message per 6 hours, with no "resolved" message. Logging resumes at the workspace's reset hour. About US$0.50 a month. The record and the rule have not been observed in production.

## Confirm the cause

Read-only queries for the `loganalytics-<suffix>` workspace. Jon runs them, or names them in an approval. Querying does not add ingestion.

Is the cap hit, and when:

```kusto
_LogOperation
| where TimeGenerated > ago(7d)
| where Category =~ "Ingestion" and (Detail has "OverQuota" or Operation has "Data collection")
| project TimeGenerated, Operation, Detail
```

The reset hour is shown under the workspace's Usage and estimated costs, Daily cap.

Volume by table:

```kusto
Usage
| where TimeGenerated > ago(3d) and IsBillable
| summarize GB = sum(Quantity) / 1000 by DataType
| order by GB desc
```

Volume by log source:

```kusto
AppTraces
| where TimeGenerated > ago(1d)
| summarize MB = sum(_BilledSize) / 1e6, Records = count()
    by AppRoleName,
       Source = iff(Message startswith "MemoryProbe.", "MemoryProbe", tostring(Properties.CategoryName)),
       SeverityLevel
| top 25 by MB
```

## Options

Prices are approximate list prices for Analytics Logs, about US$2.30 to 3.00 per GB, with 5 GB a month free per billing account (shared with any other workspace on it). Check the Azure pricing page for the region before deciding.

| Option | Cost | Effect and risk |
|---|---|---|
| A. Stop writing lines that say nothing (done with this document) | None | The api's `Authorised.` and `Response Gathered.` lines are now Debug: two fewer records per request. The line with the url and method stays. Small saving on its own |
| B. Turn the api memory probe off once #1949 has enough data | None | Two fewer Warning records per request |
| C. Move busy Information categories to Warning, or single lines to Debug, after the volume query | None | Probably the largest saving, but these categories were made Information to explain merges, lookups and hero skips. Choose from the numbers |
| D. Lower trace sampling from 25% | None | Does not touch logs. The failed-execution and hourly indexer miss alerts count sampled requests, so they would miss more and false-alarm more |
| E. Raise the cap to 0.5 GB a day | About US$23 to 30 a month if every day reaches it | Removes or shortens the gap. The bill follows what is actually sent |
| F. Alert when the cap is reached | A log alert rule, about US$1 a month or less | No more silent gaps. Does not recover anything |

## Recommendation

1. Take A now, and B when #1949 is done.
2. Run the three queries before changing levels or sampling.
3. If losing errors in the gap matters before then, raise the cap to 0.5 for one or two weeks (a few US dollars for a week even if every day reaches it), then set it from the measured volume after C.
4. Leave sampling at 25%.

**Jon's choices:** whether to raise the cap and to what, whether to add the cap alert, and approval for the queries (or running them himself).
