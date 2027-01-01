# Cult Podcasts (Reddit Podcast Poster)

A .NET solution for [cultpodcasts.com](https://cultpodcasts.com): discover podcasts, index episodes from multiple providers, enrich metadata, publish to social channels, and expose a public API.

**Auth0 roles and permissions** (SPA roles vs JWT scopes; Azure `HandleRequest` gates): [`website/cultpodcasts/docs/auth0-roles-and-permissions.md`](../../website/cultpodcasts/docs/auth0-roles-and-permissions.md)

Primary data is stored in **Azure Cosmos DB** with detached `Podcasts` and `Episodes` containers. Episode search uses **Azure AI Search**.

Licensed under the MIT license.

## Repository layout

| Path | Purpose |
|------|---------|
| `Cloud/` | Azure Functions apps — **Api**, **Discovery**, **Indexer** |
| `Class-Libraries/` | Shared domain, persistence, podcast-service integrations, posting |
| `Class-Libraries/RedditPodcastPoster.EpisodeLookup/` | **Episode lookup clearing-house**: plans and runs every Spotify/Apple single-episode lookup for all use cases (index, submit, discovery, enrich). Read its [README](Class-Libraries/RedditPodcastPoster.EpisodeLookup/README.md) before changing it |
| `Console-Apps/` | Local CLI tools for indexing, enrichment, and ops — see [`Console-Apps/README.md`](Console-Apps/README.md) |
| `Infrastructure/` | Bicep templates for Azure resources and function app settings |
| `docs/` | Cost analysis and operational runbooks |

## Azure Functions (production)

| App | Role |
|-----|------|
| `api-infra` | Public HTTP API, URL submission, search indexing triggers |
| `discover-infra` | Scheduled podcast discovery (Listen Notes, Spotify, YouTube, Taddy) |
| `indexer-infra` | Scheduled indexing, categorisation, Reddit/Twitter/Bluesky posting |

**Production path:** merge a PR into `main` → [`.github/workflows/deploy.yml`](.github/workflows/deploy.yml) (**Provision and Deploy**) builds and deploys all three. Production app settings are defined in [`Infrastructure/functions.bicep`](Infrastructure/functions.bicep) and applied during provisioning. See [docs/deployment.md](docs/deployment.md) and [`.cursor/rules/production-deploy-truth.mdc`](.cursor/rules/production-deploy-truth.mdc).

**Fallback — local code-only deploy** (when Actions is down, or an explicit script / **deploy functions & clis** request; does not change app settings):

```powershell
.\scripts\deploy-api.ps1
.\scripts\deploy-discover.ps1
.\scripts\deploy-indexer.ps1
```

These call `scripts/deploy-function-local.ps1` internally with the correct `-FunctionName`. Defaults: resource group `AutomatedInfra`, apps `api-infra` / `discover-infra` / `indexer-infra`, storage `cultpodcastsstg`. Requires `az login` and blob upload permissions. Full interim map: [docs/interim-deployment.md](docs/interim-deployment.md).

## Configuration

### Console apps (local)

Console apps share one user-secrets store (`UserSecretsId` on each `.csproj`). In Development, secrets load automatically via `AddSecrets()`.

Set a value:

```powershell
dotnet user-secrets set "cosmosdb:Endpoint" "https://....documents.azure.com:443/" --project Console-Apps/Index/Index.csproj
```

Console apps also accept environment variables prefixed with `RedditPodcastPoster_` (e.g. `RedditPodcastPoster_youtubeChannel__PreferUploadsPlaylist=true`).

### Azure Functions (production)

Function apps use **application settings** with `__` as the section separator (e.g. `cosmosdb__Endpoint`, `indexer__ReleasedDaysAgo`). See `functions.bicep` for the canonical list.

### Azure Functions (local)

Cloud projects (`Cloud/Indexer`, `Cloud/Discovery`, `Cloud/Api`) share the same `UserSecretsId` as console apps. In Development, configuration loads from **dotnet user-secrets** — not from `local.settings.json` Values for secrets.

**Do not put API keys in `local.settings.json`.** Use that file only for non-secret host settings (storage emulator, timer disables, indexer tuning). YouTube keys: [`docs/youtube-keys.md`](docs/youtube-keys.md).

```powershell
dotnet user-secrets set "youtube:Applications:13:ApiKey" "YOUR_KEY_PLACEHOLDER" --project Cloud/Indexer/Indexer.csproj
```

To convert a user-secrets JSON file to app-setting names:

```powershell
dotnet run --project Console-Apps/MigrateConfig -- secrets path-to-secrets.json
```

### Common settings (local user-secrets)

Use colon notation in user-secrets; Azure uses `__` instead of `:`.

**`cosmosdb:LookUpsContainer` is required for local runs.** It has no default. The D1 push-retry queue (#1709) and the other LookUps singletons are stored in this container, so a Cloud or console host with the value missing fails at startup, with a message that names the key. Set it in dotnet user-secrets (secrets.json):

```
dotnet user-secrets set "cosmosdb:LookUpsContainer" "LookUps" --project Cloud/Indexer/Indexer.csproj
```

```json
{
  "cosmosdb:Endpoint": "https://xxxx.documents.azure.com:443/",
  "cosmosdb:AuthKeyOrResourceToken": "xxxx",
  "cosmosdb:DatabaseId": "cultpodcasts-db",
  "cosmosdb:PodcastsContainer": "Podcasts",
  "cosmosdb:EpisodesContainer": "Episodes",
  "cosmosdb:TvShowsContainer": "TvShows",
  "cosmosdb:TvShowEpisodesContainer": "TvShowEpisodes",
  "cosmosdb:FilmsContainer": "Films",
  "cosmosdb:NewsOrganisationsContainer": "NewsOrganisations",
  "cosmosdb:NewsShowsContainer": "NewsShows",
  "cosmosdb:NewsPodcastsContainer": "NewsPodcasts",
  "cosmosdb:NewsReportsContainer": "NewsReports",
  "cosmosdb:SubjectsContainer": "Subjects",
  "cosmosdb:PeopleContainer": "People",
  "cosmosdb:ActivitiesContainer": "Activity",
  "cosmosdb:DiscoveryContainer": "Discovery",
  "cosmosdb:DiscoverySubmissionsContainer": "DiscoverySubmissions",
  "cosmosdb:LookUpsContainer": "LookUps",
  "cosmosdb:FileKeyClaimsContainer": "FileKeyClaims",
  "cosmosdb:TitleCasingRulesContainer": "TitleCasingRules",
  "cosmosdb:PushSubscriptionsContainer": "PushSubscriptions",
  "cosmosdb:EpisodeLookupMissesContainer": "EpisodeLookupMisses",
  "cosmosdb:ParentKindTransferJobsContainer": "ParentKindTransferJobs",
  "cosmosdb:ParentMergeJobsContainer": "ParentMergeJobs",
  "cosmosdb:ParentMergeBackupsContainer": "ParentMergeBackups",
  "cosmosdb:IndexPreviewHandoffsContainer": "IndexPreviewHandoffs",
  "cosmosdb:BacklogConfirmJobsContainer": "BacklogConfirmJobs",
  "cosmosdb:DiscoveryIdentityHoldsContainer": "DiscoveryIdentityHolds",
  "cosmosdb:StagedSubmissionsContainer": "StagedSubmissions",
  "cosmosdb:StagedSubmissionClaimsContainer": "StagedSubmissionClaims",
  "cosmosdb:UseGateway": false,

  // TitleCasingRules container (PK /language) is defined in Infrastructure/cosmos-db.bicep
  // and already provisioned in prod; keep app setting in sync via functions.bicep.

  "spotify:ClientId": "xxxx",
  "spotify:ClientSecret": "xxxx",

  "reddit:AppId": "xxxx",
  "reddit:AppSecret": "xxxx",
  "reddit:RefreshToken": "xxxx",

  "youtubeChannel:PreferUploadsPlaylist": true,

  "searchIndex:Url": "https://xxxx.search.windows.net",
  "searchIndex:Key": "xxxx",
  "searchIndex:IndexName": "cultpodcasts",
  "searchIndex:IndexerName": "cultpodcasts-indexer",

  "subreddit:SubredditName": "cultpodcasts",
  "subreddit:SubredditTitleMaxLength": 300,

  "postingCriteria:minimumDuration": "0:09:00",
  "postingCriteria:TweetDays": 2,
  "postingCriteria:RedditDays": 2,
  "postingCriteria:BlueSkyDays": 2,
  "postingCriteria:CategoriserDays": 2,

  "delayedYouTubePublication:EvaluationThreshold": "6:00:00",

  "cloudflare:AccountId": "xxxx",
  "cloudflare:R2AccessKey": "xxxx",
  "cloudflare:R2SecretKey": "xxxx",

  "twitter:ConsumerKey": "xxxx",
  "twitter:ConsumerSecret": "xxxx",
  "twitter:AccessToken": "xxxx",
  "twitter:AccessTokenSecret": "xxxx",

  "bluesky:Identifier": "xxxx",
  "bluesky:Password": "xxxx",

  "api:Endpoint": "https://api.cultpodcasts.com",

  "auth0client:Domain": "xxxx.auth0.com",
  "auth0client:Audience": "https://xxxx",
  "entra:Scope": "api://xxxx/.default",
  "entra:TenantId": "xxxx",

  "tmdb:ApiKey": "xxxx",

  "thetvdb:ApiKey": "xxxx"
}
```

`tmdb:ApiKey` (Azure app setting `tmdb__ApiKey`, Key Vault secret `Tmdb-ApiKey`) is either a TMDB v3 API key, sent as the `api_key` query parameter, or a read-access token (a JWT), sent as `Authorization: Bearer`.

`thetvdb:ApiKey` (Azure app setting `thetvdb__ApiKey`, Key Vault secret `TheTvdb-ApiKey`) is the TheTVDB API v4 project key. It is sent in the login body, then calls use the returned bearer token.

`Index` / `SubmitUrl` (and Cloud Indexer/Api) call the edge hero API via `AddEdgeApiClient`. Committed `api:Endpoint` / source defaults stay **`https://api.cultpodcasts.com`**. Production `api__Endpoint` is a **Key Vault secret** (`Api-Endpoint` → `@secure()` bicep param) — same deploy-time pattern as other secrets. **Never commit personal `*.workers.dev` hosts** (or any alternate edge host) in bicep, appsettings, or docs; set them only in KV / Azure app settings / local user-secrets when Free-plan Bot Fight Mode blocks machine calls against the custom domain. Long-term: Pro WAF skip for Bearer on `/hero-curation` so M2M can use `api.cultpodcasts.com`. See [docs/deployment.md](docs/deployment.md) (§ Edge API endpoint) and Api `docs/hero-curation-m2m-edge.md`. In `Index` / `SubmitUrl` those hero calls use your own Azure CLI sign-in, not Auth0 ([Console-Apps/README.md](Console-Apps/README.md#hero-promotion-sign-in-index-submiturl)).

Additional production-only settings (Auth0, YouTube, Listen Notes, Taddy, push notification keys, etc.) are in `Infrastructure/functions.bicep`. Production secrets are read from Key Vault at **deploy time** (`functions.bicepparam`) and written as **literal** app-setting values — the running app never calls Key Vault. For YouTube key layout, local user-secrets, and interim manual apply steps, see [docs/youtube-keys.md](docs/youtube-keys.md).

### YouTube channel episode retrieval

When a podcast has only a `YouTubeChannelId`, episode lookup can use **Search.List** or the channel **uploads playlist**. Some channels reject search with `accountDelegationForbidden`; the uploads playlist is the reliable fallback.

| Setting | Where | Effect |
|---------|-------|--------|
| `youtubeChannel:PreferUploadsPlaylist` | User secrets (local CLI) | Skip search; use uploads playlist for all channel-only podcasts |
| `youtubeChannel__PreferUploadsPlaylist` | Azure app settings (indexer + api) | Same, in production |

Per-podcast `YouTubeChannelSearchForbidden` is also persisted when search fails at runtime.

### Reddit refresh token

Generate a Reddit refresh token using [Reddit.NET](https://github.com/sirkris/Reddit.NET) — see [this walkthrough](https://www.youtube.com/watch?v=xlWhLyVgN2s).

## Useful console apps

Full CLI reference (all apps, modes, and flags): [`Console-Apps/README.md`](Console-Apps/README.md).

| App | Typical use |
|-----|-------------|
| `Index` | Index episodes for one or more podcasts |
| `Discover` | Run discovery locally |
| `Poster` | Post episodes to Reddit |
| `EnrichExistingEpisodesFromPodcastServices` | Backfill Spotify/Apple/YouTube URLs |
| `EnrichYouTubeOnlyPodcasts` | Enrich YouTube-only channel podcasts |
| `PublishR2` | Publish languages/people/search-suggestions/homepage JSON to R2, or subject flairs to Reddit |
| `RemoveEpisodes` | Remove matching episodes (`remove`) or restore from a log (`restore`) |
| `MigrateConfig` | Convert user-secrets or launchSettings JSON to Azure app-setting JSON |
| `SubmitUrl` | Submit a URL via the same path as the API |

Run from the app directory: `dotnet run --project Console-Apps/Index -- [args]`

### Published CLI tools (PATH)

For **local dev convenience**, build console apps into a single folder of standalone executables on your PATH:

```powershell
.\scripts\publish-console-apps.ps1
# Opt out of concurrent publish (default is parallel after a sequential pre-build; requires pwsh 7+):
.\scripts\publish-console-apps.ps1 -Sequential
```

Output defaults to `artifacts\tools\` (gitignored). Publish runs in parallel by default; pass `-Sequential` for the slower one-at-a-time path. Add that folder to your PATH, then run tools by name (e.g. `Discover`, `Index`, `Poster`):

```powershell
$tools = (Resolve-Path 'artifacts\tools').Path
[Environment]::SetEnvironmentVariable('Path', "$env:Path;$tools", 'User')
```

| Publish profile | Apps | Why |
|-----------------|------|-----|
| **Self-contained** (default) | All published console apps | Uses reflection-based DI, `CommandLineParser`, Cosmos DB, and reflection JSON — not compatible with Native AOT without broad rewrites. |

Published tools use the same shared user-secrets store as `dotnet run` (same `UserSecretsId`). Per-app `appsettings.json` files are not copied into `artifacts\tools` (they would overwrite each other); run `dotnet run` from the app directory when you need bundled defaults such as `postingCriteria`.

## Libraries

### Podcast and metadata providers

- [Google.Apis.YouTube.v3](https://developers.google.com/youtube/v3) — YouTube Data API
- [SpotifyAPI.Web](https://github.com/JohnnyCrazy/SpotifyAPI-NET) — Spotify Web API
- [iTunesSearch](https://github.com/danesparza/iTunesSearch) — Apple Podcasts / iTunes lookup
- [PodcastAPI](https://www.nuget.org/packages/PodcastAPI) — Listen Notes discovery and search
- [GraphQL.Client](https://github.com/graphql-dotnet/graphql-client) — Taddy GraphQL API
- [HtmlAgilityPack](https://html-agility-pack.net/) — BBC Sounds and Internet Archive scraping

### Social and publishing

- [Reddit.NET](https://github.com/sirkris/Reddit.NET) — Reddit API (vendored under `Third-Party/`)
- [idunno.Bluesky](https://github.com/idunno/bluesky-sharp) / [X.Bluesky](https://github.com/BlueskySocial/XBluesky) — Bluesky posting
- [OAuth.Net](https://www.nuget.org/packages/OAuth.Net) — Twitter/X OAuth 1.0a
- [WebPush](https://github.com/web-push-libs/web-push-csharp) — browser push notifications

### Azure and hosting

- [Microsoft.Azure.Functions.Worker](https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide) — isolated .NET Functions (Api, Discovery, Indexer)
- [Microsoft.DurableTask](https://learn.microsoft.com/azure/azure-functions/durable/durable-functions-overview) — orchestrations and timers
- [Microsoft.Azure.Cosmos](https://learn.microsoft.com/azure/cosmos-db/) — document persistence
- [Azure.Search.Documents](https://learn.microsoft.com/azure/search/) — episode search index
- [Azure.AI.TextAnalytics](https://learn.microsoft.com/azure/ai-services/language-service/) — text classification
- [OpenTelemetry](https://opentelemetry.io/) + [Azure Monitor exporter](https://learn.microsoft.com/azure/azure-monitor/app/opentelemetry-enable) — production telemetry

### Storage and CDN

- [AWSSDK.S3](https://github.com/aws/aws-sdk-net/) — Cloudflare R2 (S3-compatible) content storage

### Application framework

- [Microsoft.Extensions.Hosting](https://learn.microsoft.com/dotnet/core/extensions/generic-host) — DI, configuration, logging (console apps and functions)
- [CommandLineParser](https://github.com/commandlineparser/commandline) — CLI argument parsing

### Utilities

- [FuzzySharp](https://github.com/JakeBayer/FuzzySharp) — fuzzy title matching (YouTube episode resolution)
- [Newtonsoft.Json](https://www.newtonsoft.com/json) — Cosmos DB serialization

### Testing

- [xUnit](https://xunit.net/), [FluentAssertions](https://fluentassertions.com/), [Moq.AutoMock](https://github.com/mmoore99/auto-moq), [AutoFixture](https://github.com/AutoFixture/AutoFixture)
