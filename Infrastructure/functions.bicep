@description('Location for resources.')
param location string = resourceGroup().location

@description('Suffix to use for resources')
param suffix string = uniqueString(resourceGroup().id)

@description('Name for the Storage Account')
param storageName string

@secure()
param auth0ClientId string
@secure()
param auth0ClientSecret string
@secure()
@description('Edge API base URL written to api__Endpoint (deploy-time literal). Public default is https://api.cultpodcasts.com. Free-plan Bot Fight M2M bypass host lives only in Key Vault secret Api-Endpoint — never commit personal workers.dev domains.')
param apiEndpoint string
@secure()
param blueskyPassword string
@secure()
@description('Auth0 search-index-writer M2M client id, prod tenant (RPP #1460). Key Vault SearchIndex-Writer-ClientId.')
param searchIndexWriterClientId string
@secure()
@description('Auth0 search-index-writer M2M client secret, prod tenant (RPP #1460). Key Vault SearchIndex-Writer-ClientSecret.')
param searchIndexWriterClientSecret string
@description('D1 search sync (SP-2.1) to the production search index (api Worker POST /search/admin/docs). Off until Jon switches it on.')
param d1SearchProductionEnabled bool = false
@description('Send the parent podcast ids on D1 episode documents (RPP #1706). Needs Api migration 0007 (Api PR #384) applied and its Worker live: the Worker rejects unknown keys. Production passes true in functions.bicepparam; off writes NULL over stored ids as documents are re-sent.')
param d1SearchSendPodcastIds bool = false
@secure()
@description('Entra scope (api://{appId}/.default) of the api Worker app registration, for the api and indexer managed identity (RPP #1918). Key Vault secret Entra-ApiScope. A value not starting with api:// (for example off) keeps the D1 search writer and hero curation on Auth0.')
param entraApiScope string
@description('Disables discover and indexer timer functions so a host start cannot run schedules. Production passes false.')
param disableScheduledFunctions bool = false
@secure()
param cloudflareAccountId string
@secure()
param cloudflareKVApiToken string
@secure()
param cloudflareR2AccessKey string
@secure()
param cloudflareR2SecretKey string
@secure()
param cosmosdbAuthKeyOrResourceToken string
@secure()
param cosmosdbEndpoint string
@secure()
param listenNotesKey string
@secure()
param pushSubscriptionsPrivateKey string
@secure()
param pushSubscriptionsPublicKey string
@secure()
param redditAppId string
@secure()
param redditAppSecret string
@secure()
param redditRefreshToken string
@secure()
param redditAdminAppId string
@secure()
param redditAdminAppSecret string
@secure()
param redditAdminRefreshToken string
@secure()
param searchIndexKey string
@secure()
param searchIndexUrl string
@secure()
param spotifyClientId string
@secure()
param spotifyClientSecret string
@secure()
param taddyApiKey string
@secure()
param taddyUserId string
@description('TMDB API Read Access Token sent as Authorization Bearer. Not a v3 query key. Key Vault secret Tmdb-ApiKey.')
@secure()
param tmdbApiKey string
@description('TheTVDB API v4 project key. Key Vault secret TheTvdb-ApiKey.')
@secure()
param thetvdbApiKey string
@secure()
param textanalyticsApiKey string
@secure()
param textanalyticsEndPoint string
@description('X OAuth 1.0a access token. Deploy-time Key Vault secret Twitter-AccessToken via functions.bicepparam az.getSecret (literal app setting at runtime — same pattern as other secrets).')
@secure()
param twitterAccessToken string
@description('X OAuth 1.0a access token secret. Key Vault secret Twitter-AccessTokenSecret.')
@secure()
param twitterAccessTokenSecret string
@description('X OAuth 1.0a API key (consumer key). Key Vault secret Twitter-ConsumerKey.')
@secure()
param twitterConsumerKey string
@description('X OAuth 1.0a API key secret (consumer secret). Key Vault secret Twitter-ConsumerSecret.')
@secure()
param twitterConsumerSecret string
@description('X user id for timeline reads. Key Vault secret Twitter-TwitterId.')
@secure()
param twitterTwitterId string
@description('X auth. functions.bicepparam sets OAuth2. The default OAuth1 remains if that param is omitted. Set OAuth2 only after XOAuth2Authorize --execute has saved a token pair (issue #1201).')
@allowed([
  'OAuth1'
  'OAuth2'
])
param twitterAuthMode string = 'OAuth1'
@description('X OAuth 2.0 confidential-client Client ID. Key Vault secret Twitter-OAuth2ClientId.')
@secure()
param twitterOAuth2ClientId string = ''
@description('X OAuth 2.0 confidential-client Client Secret. Key Vault secret Twitter-OAuth2ClientSecret.')
@secure()
param twitterOAuth2ClientSecret string = ''
@secure()
param youTubeApiKey0 string
@secure()
param youTubeApiKey1 string
@secure()
param youTubeApiKey2 string
@secure()
param youTubeApiKey3 string
@secure()
param youTubeApiKey4 string
@secure()
param youTubeApiKey5 string
@secure()
param youTubeApiKey6 string
@secure()
param youTubeApiKey7 string
@secure()
param youTubeApiKey8 string
@secure()
param youTubeApiKey9 string
@secure()
param youTubeApiKey10 string
@secure()
param youTubeApiKey11 string
@secure()
param youTubeApiKey12 string
@secure()
param youTubeApiKey14 string
@secure()
param youTubeApiKey15 string
@secure()
param youTubeApiKey16 string

@description('Enable provisioning of budget and monitoring alerts.')
param enableAlerts bool = true

@description('Optional email address for alert notifications. Leave empty to rely on role notifications only.')
param alertEmailAddress string = ''

resource storage 'Microsoft.Storage/storageAccounts@2022-05-01' existing = {
  name: storageName
}

resource storageQueueService 'Microsoft.Storage/storageAccounts/queueServices@2022-05-01' existing = {
  parent: storage
  name: 'default'
}

// The scale controller queries this poison queue on every host start. The apply
// function only created the primary queue, so GetProperties returned 404.
// Name is DiscoverySubmissionApplyQueueMessage.PoisonQueueName
// ("discovery-submission-apply" + "-poison"). Do not drift from that constant.
resource discoverySubmissionApplyPoisonQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'discovery-submission-apply-poison'
}

// #1854: every [QueueTrigger] queue must exist before the host starts. The scale
// controller calls GetProperties on each trigger queue on every host start, and the
// producers only CreateIfNotExists on first enqueue, so a missing queue logs
// "Error querying for queue scale status" (404). Names mirror
// DiscoverySubmissionApplyQueueMessage.QueueName, PodcastBacklogConfirmQueueMessage.QueueName,
// PodcastKindTransferQueueMessage.QueueName
// and EliminationTermSweepQueueMessage.QueueName; a FunctionHost.Tests business rule
// (QueueTriggerDeclarationRules) fails when a trigger queue is not declared here.
// The -poison queues are declared too so the host never meets a 404 on them.
resource discoverySubmissionApplyQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'discovery-submission-apply'
}

resource podcastBacklogConfirmQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'podcast-backlog-confirm'
}

resource podcastBacklogConfirmPoisonQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'podcast-backlog-confirm-poison'
}

resource podcastKindTransferQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'podcast-kind-transfer'
}

resource podcastKindTransferPoisonQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'podcast-kind-transfer-poison'
}

// PodcastMergeQueueMessage.QueueName (#1921)
resource podcastMergeQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'podcast-merge'
}

resource podcastMergePoisonQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'podcast-merge-poison'
}

resource eliminationTermSweepQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'elimination-term-sweep'
}

resource eliminationTermSweepPoisonQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2022-05-01' = {
  parent: storageQueueService
  name: 'elimination-term-sweep-poison'
}

resource applicationInsights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: 'ai-${suffix}'
}

resource logAnalyticsWorkspace 'Microsoft.OperationalInsights/workspaces@2022-10-01' existing = {
  name: 'loganalytics-${suffix}'
}

var loggingLevel = 'Warning'
var runtime = 'dotnet-isolated'
var auth0Audience= 'https://api.cultpodcasts.com/'
var auth0Domain= 'auth.cultpodcasts.com'
var redditUserAgent= 'CultpodcastsBot/1.0'

var jobHostLogging= {
    AzureFunctionsJobHost__Logging__ApplicationInsights__LogLevel__Default: 'Warning'
    AzureFunctionsJobHost__Logging__Console__LogLevel__Default: loggingLevel
    AzureFunctionsJobHost__Logging__Debug__LogLevel__Default: 'Warning'
    AzureFunctionsJobHost__Logging__LogLevel__Default: 'Warning'
}

var logging= {
    Logging__LogLevel__Default: 'Warning'
    'Logging__LogLevel__Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler': 'Warning'
    Logging__LogLevel__Function: loggingLevel
    Logging__LogLevel__Azure: loggingLevel
    Logging__LogLevel__RedditPodcastPoster: 'Warning'
    Logging__LogLevel__Indexer: 'Information'
    Logging__LogLevel__Api: 'Information'
    Logging__LogLevel__Discovery: 'Information'
    // Legacy App Insights sampling — ignored when host.json telemetryMode is OpenTelemetry.
    Logging__ApplicationInsights__SamplingSettings__IsEnabled: 'true'
    Logging__ApplicationInsights__SamplingSettings__ExcludedTypes: ''
    Logging__ApplicationInsights__EnableLiveMetricsFilters: 'true'
    OTEL_TRACES_SAMPLER: 'microsoft.fixed_percentage'
    OTEL_TRACES_SAMPLER_ARG: '0.25'
    APPLICATIONINSIGHTS_SAMPLING_PERCENTAGE: '25'
}

var memoryProbe = {
    memoryProbe__Enabled: 'false'
}

// RPP #1949: the probe is on for the api app only while its memory use is collected. It logs two Warning records per
// HTTP request against the workspace's daily cap, so remove this override once there is enough data.
var apiMemoryProbe = {
    memoryProbe__Enabled: 'true'
}

var api= {
    api__Endpoint: apiEndpoint
}

var auth0StagingDomain= 'auth-staging.cultpodcasts.com'
// Feature switch: set auth0__Staging__Trust to 'false' to reject staging Auth0 JWTs
// (api-preview) without removing staging domain/issuer settings.
var auth0= {
    auth0__Audience: auth0Audience
    auth0__Domain: auth0Domain
    auth0__Issuer: 'https://auth.cultpodcasts.com/'
    auth0__Staging__Domain: auth0StagingDomain
    auth0__Staging__Issuer: 'https://${auth0StagingDomain}/'
    auth0__Staging__Trust: 'true'
}

var auth0Client= {
    auth0client__Audience: auth0Audience
    auth0client__ClientId: auth0ClientId
    auth0client__ClientSecret: auth0ClientSecret
    auth0client__Domain: auth0Domain
}

// D1 search sync (epic #1312 SP-2.1 / SP-2.5): the Functions mirror search writes to the production D1 index
// through the api Worker's POST /search/admin/docs with the prod-tenant Auth0 search-index-writer M2M token.
// The host, Auth0 domain and audience are the existing api__Endpoint (the Bot Fight bypass host, Key Vault
// Api-Endpoint), auth0client__Domain and auth0client__Audience. There are only production Functions, so there
// is no preview target. Off until Jon switches d1SearchProductionEnabled on. The client id/secret come from
// Key Vault (SearchIndex-Writer-ClientId / -ClientSecret) like the other Auth0 secrets.
var d1Search= {
    d1Search__Enabled: string(d1SearchProductionEnabled)
    d1Search__SendPodcastIds: string(d1SearchSendPodcastIds)
    d1Search__ClientId: searchIndexWriterClientId
    d1Search__ClientSecret: searchIndexWriterClientSecret
}

var bluesky= {
    bluesky__HashTag: 'Cult'
    bluesky__Identifier: 'cultpodcasts.com'
    bluesky__Password: blueskyPassword
    bluesky__ReuseSession: 'true'
    bluesky__WithEpisodeUrl: 'true'
    bluesky__ShortUrlOnlyWhenShareImage: 'false'
    bluesky__MaxFailures: 5
    bluesky__MaxPosts: 5
}

var cloudflare= {
    cloudflare__AccountId: cloudflareAccountId
    cloudflare__KVApiToken: cloudflareKVApiToken
    cloudflare__R2AccessKey: cloudflareR2AccessKey
    cloudflare__R2SecretKey: cloudflareR2SecretKey
}

var content= {
    content__BucketName: 'content'
    content__DiscoveryInfoKey: 'discovery-info'
    content__FlairsKey: 'flairs'
    content__HomepageKey: 'homepage'
    content__LanguagesKey: 'languages'
    content__PreProcessedHomepageKey: 'homepage-ssr'
    content__SubjectsKey: 'subjects'
    content__PeopleKey: 'people'
    content__SearchSuggestionsKey: 'search-suggestions'
    content__SitemapKeyPrefix: 'sitemap'
    content__SitemapSiteOrigin: 'https://cultpodcasts.com'
}

// Shared Cosmos settings for ALL function apps (api / discover / indexer) via coreSettings.
// CosmosDbSettingsValidator fails host start if any container key is blank
// (e.g. missing cosmosdb__TitleCasingRulesContainer → OptionsValidationException / exit 134).
// Keep this object complete whenever CosmosDbSettings gains a required property.
var cosmosdb= {
    cosmosdb__AuthKeyOrResourceToken: cosmosdbAuthKeyOrResourceToken
    cosmosdb__DatabaseId: 'cultpodcasts-db'
    cosmosdb__Endpoint: cosmosdbEndpoint
    cosmosdb__PodcastsContainer: 'Podcasts'
    cosmosdb__EpisodesContainer: 'Episodes'
    cosmosdb__TvShowsContainer: 'TvShows'
    cosmosdb__TvShowEpisodesContainer: 'TvShowEpisodes'
    cosmosdb__FilmsContainer: 'Films'
    cosmosdb__NewsOrganisationsContainer: 'NewsOrganisations'
    cosmosdb__NewsShowsContainer: 'NewsShows'
    cosmosdb__NewsPodcastsContainer: 'NewsPodcasts'
    cosmosdb__NewsReportsContainer: 'NewsReports'
    cosmosdb__SubjectsContainer: 'Subjects'
    cosmosdb__PeopleContainer: 'People'
    cosmosdb__ActivitiesContainer: 'Activity'
    cosmosdb__DiscoveryContainer: 'Discovery'
    cosmosdb__DiscoverySubmissionsContainer: 'DiscoverySubmissions'
    cosmosdb__LookUpsContainer: 'LookUps'
    cosmosdb__FileKeyClaimsContainer: 'FileKeyClaims'
    cosmosdb__TitleCasingRulesContainer: 'TitleCasingRules'
    cosmosdb__PushSubscriptionsContainer: 'PushSubscriptions'
    cosmosdb__EpisodeLookupMissesContainer: 'EpisodeLookupMisses'
    cosmosdb__ParentKindTransferJobsContainer: 'ParentKindTransferJobs'
    cosmosdb__IndexPreviewHandoffsContainer: 'IndexPreviewHandoffs'
    cosmosdb__BacklogConfirmJobsContainer: 'BacklogConfirmJobs'
    cosmosdb__ParentMergeJobsContainer: 'ParentMergeJobs'
    cosmosdb__ParentMergeBackupsContainer: 'ParentMergeBackups'
    cosmosdb__DiscoveryIdentityHoldsContainer: 'DiscoveryIdentityHolds'
    cosmosdb__StagedSubmissionsContainer: 'StagedSubmissions'
    cosmosdb__StagedSubmissionClaimsContainer: 'StagedSubmissionClaims'
    cosmosdb__UseGateway: 'false'
}

var delayedPublication= {
    delayedYouTubePublication__EvaluationThreshold: '6:00:00'
}

var youtubeChannel= {
    youtubeChannel__PreferUploadsPlaylist: 'true'
}

var discover= {
    discover__EnrichFromApple: 'true'
    discover__EnrichFromSpotify: 'true'
    discover__ExcludeSpotify: 'false'
    discover__IgnoreTerms__0: 'cult of the lamb'
    discover__IgnoreTerms__1: 'cult of lamb'
    discover__IgnoreTerms__2: 'COTL'
    discover__IgnoreTerms__3: 'cult of the lab'
    discover__IgnoreTerms__4: 'Cult of the Lamp'
    discover__IgnoreTerms__5: 'Cult of the Lumb'
    discover__IgnoreTerms__6: 'Blue Oyster Cult'
    discover__IgnoreTerms__7: 'Blue Öyster Cult'
    discover__IgnoreTerms__8: 'Living Colour'
    discover__IgnoreTerms__9: 'She Sells Sanctuary'
    discover__IgnoreTerms__10: 'Far Cry'
    discover__IgnoreTerms__11: 'cult classic'
    discover__IgnoreTerms__12: 'cult film'
    discover__IgnoreTerms__13: 'cult movie'
    discover__IgnoreTerms__14: 'cult cinema'
    discover__IgnoreTerms__15: 'cult-classic'
    discover__IgnoreTerms__16: 'cult-film'
    discover__IgnoreTerms__17: 'cult-movie'
    discover__IgnoreTerms__18: 'cult-cinema'
    discover__IncludeListenNotes: 'true'
    discover__IncludeTaddy: 'true'
    discover__IncludeYouTube: 'true'
    discover__Queries__0__DiscoverService: 'ListenNotes'
    discover__Queries__0__Term: 'Cult'
    discover__Queries__1__DiscoverService: 'ListenNotes'
    discover__Queries__1__Term: 'Cults'
    discover__Queries__2__DiscoverService: 'Spotify'
    discover__Queries__2__Term: 'Cult'
    discover__Queries__3__DiscoverService: 'Spotify'
    discover__Queries__3__Term: 'Cults'
    discover__Queries__4__DiscoverService: 'YouTube'
    discover__Queries__4__Term: 'Cult'
    discover__Queries__5__DiscoverService: 'YouTube'
    discover__Queries__5__Term: 'Cults'
    discover__Queries__6__DiscoverService: 'Taddy'
    discover__Queries__6__Term: 'Cult'
    discover__DynamicLookbackOverlap: '00:10:00'
    discover__TaddyOffset: '2:00:00'
}

var indexer= {
    indexer__ByPassYouTube: false
    indexer__ReleasedDaysAgo: '2'
}

var listenNotes= {
    listenNotes__RequestDelaySeconds: '2'
    listenNotes__Key: listenNotesKey
}

var poster= {
    poster__ReleasedDaysAgo: '4'
    poster__MaxPosts: '15'
}

var postingCriteria= {
    postingCriteria__minimumDuration: '0:9:00'
    postingCriteria__TweetDays: '2'
    postingCriteria__RedditDays: '2'
    postingCriteria__BlueSkyDays: '2'
    postingCriteria__CategoriserDays: '2'
}

var pushSubscriptions= {
    pushSubscriptions__PrivateKey: pushSubscriptionsPrivateKey
    pushSubscriptions__PublicKey: pushSubscriptionsPublicKey
    pushSubscriptions__Subject: 'mailto:vapid@cultpodcasts.com'
}

// Push to admin subscribers when a new AI discovery review arrives (#1777). ON in production (#1783). The Api host reads Enabled; the Discovery host reads OverdueEnabled. To turn off set 'false' (code default is off).
var discoveryReviewNotifications= {
    discoveryReviewNotifications__Enabled: 'true'
    // Overdue-review sweep (#1782, Discovery host) has its OWN switch: Enabled above never turns it on. ON in production (#1777).
    discoveryReviewNotifications__OverdueEnabled: 'true'
    // Push when a submitted link is waiting on the pending page (#2331, Api host).
    discoveryReviewNotifications__PendingSubmissionsEnabled: 'true'
}

// Staged submits (#1211 / #1687). Only the Api host reads it (UrlSubmission is registered by Cloud/Api only). Rollback: set 'false' here and provision (not the portal; app-settings.bicep unions over portal edits). While off, pending items cannot be read; a full curator can still commit or discard one. They expire by ttl. See docs/deployment.md.
var submitStaging= {
    submitStaging__Enabled: 'true'
}

var reddit= {
    reddit__AppId: redditAppId
    reddit__AppSecret: redditAppSecret
    reddit__RefreshToken: redditRefreshToken
    reddit__UserAgent: redditUserAgent
}

var redditAdmin= {
    redditAdmin__AppId: redditAdminAppId
    redditAdmin__AppSecret: redditAdminAppSecret
    redditAdmin__RefreshToken: redditAdminRefreshToken
    redditAdmin__UserAgent: redditUserAgent
}

var redirect= {
    redirect__KVRedirectNamespaceId: '19eea88f0cb14548bcab925238a68cc4'
}

var searchIndex= {
    searchIndex__IndexerName: 'cultpodcasts-indexer'
    searchIndex__IndexName: 'cultpodcasts'
    searchIndex__Key: searchIndexKey
    searchIndex__Url: searchIndexUrl
}

var shortner= {
    shortner__KVShortnerNamespaceId: '663cd5c74988404dafbf67e1e06b21e8'
    shortner__ShortnerUrl: 'https://s.cultpodcasts.com'
}

var spotify= {
    spotify__ClientId: spotifyClientId
    spotify__ClientSecret: spotifyClientSecret
}

var subreddit= {
    subreddit__SubredditName: 'cultpodcasts'
    subreddit__SubredditTitleMaxLength: '300'
}

var taddy= {
    taddy__ApiKey: taddyApiKey
    taddy__Userid: taddyUserId
}

var tmdb= {
    tmdb__ApiKey: tmdbApiKey
}

var thetvdb= {
    thetvdb__ApiKey: thetvdbApiKey
}

var indexerActivities= {
    activities__RunIndex: 'true'
    activities__RunCategoriser: 'true'
    activities__RunPoster: 'false'
    activities__RunPublisher: 'true'
    // Hourly X posts. #1214 still has this false; keep true when that PR merges.
    activities__RunTweet: 'true'
    activities__RunBluesky: 'true'
}

var indexerTriggers = {
    AzureWebJobs_HalfHourly_Disabled: 'true'
}

var textanalytics= {
    textanalytics__ApiKey: textanalyticsApiKey
    textanalytics__EndPoint: textanalyticsEndPoint
}

var twitter= {
    twitter__AccessToken: twitterAccessToken
    twitter__AccessTokenSecret: twitterAccessTokenSecret
    twitter__ConsumerKey: twitterConsumerKey
    twitter__ConsumerSecret: twitterConsumerSecret
    twitter__HashTag: 'Cult'
    twitter__TwitterId: twitterTwitterId
    twitter__WithEpisodeUrl: 'true'
    twitter__ShortUrlOnlyWhenShareImage: 'false'
    twitter__AuthMode: twitterAuthMode
    twitter__OAuth2ClientId: twitterOAuth2ClientId
    twitter__OAuth2ClientSecret: twitterOAuth2ClientSecret
    twitter__MaxPosts: 1
    twitter__DailyBudgetDollars: '1.00'
    twitter__MaxFailures: 5
}

var youtube= {
    youtube__Applications__0__ApiKey: youTubeApiKey0
    youtube__Applications__1__ApiKey: youTubeApiKey1
    youtube__Applications__2__ApiKey: youTubeApiKey2
    youtube__Applications__3__ApiKey: youTubeApiKey3
    youtube__Applications__4__ApiKey: youTubeApiKey4
    youtube__Applications__5__ApiKey: youTubeApiKey5
    youtube__Applications__6__ApiKey: youTubeApiKey6
    youtube__Applications__7__ApiKey: youTubeApiKey7
    youtube__Applications__8__ApiKey: youTubeApiKey8
    youtube__Applications__9__ApiKey: youTubeApiKey9
    youtube__Applications__10__ApiKey: youTubeApiKey10
    youtube__Applications__11__ApiKey: youTubeApiKey11
    youtube__Applications__12__ApiKey: youTubeApiKey12
    youtube__Applications__13__ApiKey: youTubeApiKey15
    youtube__Applications__14__ApiKey: youTubeApiKey14
    youtube__Applications__15__ApiKey: youTubeApiKey16
    youtube__Applications__16__ApiKey: youTubeApiKey14
}

var youTubeKeyUsage= {
    youtube__Applications__0__Name: 'CultPodcasts'
    youtube__Applications__0__Usage: 'Cli'
    youtube__Applications__0__DisplayName: 'ApiKey-0 - Cli'
    youtube__Applications__1__Name: 'CultPodcasts'
    youtube__Applications__1__Usage: 'Indexer'
    // Indexer keys form one flat rotation ring (config order, deduped by ApiKey).
    youtube__Applications__1__DisplayName: 'Indexer-Key-01-CultPodcasts'
    youtube__Applications__2__Name: 'CultPodcasts'
    youtube__Applications__2__Usage: 'Indexer'
    youtube__Applications__2__DisplayName: 'Indexer-Key-02-CultPodcasts'
    youtube__Applications__3__Name: 'CultPodcasts'
    youtube__Applications__3__Usage: 'Indexer'
    youtube__Applications__3__DisplayName: 'Indexer-Key-03-CultPodcasts'
    youtube__Applications__4__Name: 'CultPodcasts'
    youtube__Applications__4__Usage: 'Indexer'
    youtube__Applications__4__DisplayName: 'Indexer-Key-04-CultPodcasts'
    youtube__Applications__5__Usage: 'Discover'
    youtube__Applications__5__Name: 'CultPodcasts'
    youtube__Applications__5__DisplayName: 'ApiKey-5 - Discover'
    youtube__Applications__6__Usage: 'Discover'
    youtube__Applications__6__Name: 'CultPodcasts'
    youtube__Applications__6__DisplayName: 'ApiKey-6 - Discover'
    youtube__Applications__7__Usage: 'Bluesky'
    youtube__Applications__7__Name: 'CultPodcasts'
    youtube__Applications__7__DisplayName: 'ApiKey-7 - Bluesky'
    youtube__Applications__8__Name: 'CultPodcasts'
    youtube__Applications__8__Usage: 'Indexer'
    youtube__Applications__8__DisplayName: 'Indexer-Key-05-CultPodcasts'
    youtube__Applications__9__Name: 'CultPodcasts'
    youtube__Applications__9__Usage: 'Indexer'
    youtube__Applications__9__DisplayName: 'Indexer-Key-06-CultPodcasts'
    youtube__Applications__10__Name: 'CultPodcasts'
    youtube__Applications__10__Usage: 'Indexer'
    youtube__Applications__10__DisplayName: 'Indexer-Key-07-CultPodcasts'
    youtube__Applications__11__Name: 'CultPodcasts'
    youtube__Applications__11__Usage: 'Indexer'
    youtube__Applications__11__DisplayName: 'Indexer-Key-08-CultPodcasts'
    youtube__Applications__12__Name: 'CultPodcasts'
    youtube__Applications__12__Usage: 'Api'
    youtube__Applications__12__DisplayName: 'ApiKey-12 - Api'
    youtube__Applications__13__Name: 'cultpodcasts'
    youtube__Applications__13__Usage: 'Indexer'
    youtube__Applications__13__DisplayName: 'Indexer-Key-09-CultPodcasts'
    youtube__Applications__14__Name: 'CultPodcasts'
    youtube__Applications__14__Usage: 'Indexer'
    youtube__Applications__14__DisplayName: 'Indexer-Key-10-CultPodcasts'
    youtube__Applications__15__Name: 'cultpodcasts'
    youtube__Applications__15__Usage: 'Indexer'
    youtube__Applications__15__DisplayName: 'Indexer-Key-11-CultPodcasts'
    youtube__Applications__16__Name: 'CultPodcasts'
    youtube__Applications__16__Usage: 'Indexer'
    youtube__Applications__16__DisplayName: 'Indexer-Key-12-CultPodcasts'
}

var coreSettings= union(
    jobHostLogging,
    logging,
    memoryProbe,
    api,
    auth0Client, 
    bluesky, 
    cloudflare, 
    content,
    cosmosdb, // required cosmosdb__* containers for every app — do not omit
    delayedPublication,
    pushSubscriptions, 
    discoveryReviewNotifications,
    reddit, 
    redditAdmin, 
    redirect, 
    searchIndex, 
    shortner,
    spotify, 
    subreddit,
    tmdb,
    thetvdb,
    textanalytics, 
    twitter, 
    youtube, 
    youTubeKeyUsage
)

// RPP #1918: with an api:// scope, the api and indexer apps call the api Worker's search-admin and hero-curation routes
// with their user-assigned identity's Entra token instead of an Auth0 M2M token. Any other value (off) = Auth0.
var entra= {
    entra__Scope: entraApiScope
    entra__ManagedIdentityClientId: userAssignedIdentity.properties.clientId
}

var apiSettings= union(
    coreSettings,
    apiMemoryProbe,
    auth0,
    d1Search,
    entra,
    indexer,
    postingCriteria,
    submitStaging,
    youtubeChannel
)

var discoverySettings= union(
    coreSettings,
    discover,
    listenNotes,
    taddy
)

var indexerSettings= union(
    coreSettings,
    d1Search,
    entra,
    indexer,
    poster,
    postingCriteria,
    indexerActivities,
    indexerTriggers,
    youtubeChannel
 )

var storageBlobDataOwnerRoleId  = 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b'
var storageBlobDataContributorRoleId = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
var storageQueueDataContributorId = '974c5e8b-45b9-4653-ba55-5f855dd0fb88'
var storageTableDataContributorId = '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3'
var monitoringMetricsPublisherId = '3913510d-42f4-4e42-8a64-420c390055eb'

resource userAssignedIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'user-assigned-identity-data-owner'
  location: location
}

resource roleAssignmentBlobDataOwner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(subscription().id, storage.id, userAssignedIdentity.id, 'Storage Blob Data Owner')
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataOwnerRoleId)
    principalId: userAssignedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource roleAssignmentBlob 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(subscription().id, storage.id, userAssignedIdentity.id, 'Storage Blob Data Contributor')
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributorRoleId)
    principalId: userAssignedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource roleAssignmentQueueStorage 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(subscription().id, storage.id, userAssignedIdentity.id, 'Storage Queue Data Contributor')
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageQueueDataContributorId)
    principalId: userAssignedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource roleAssignmentTableStorage 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(subscription().id, storage.id, userAssignedIdentity.id, 'Storage Table Data Contributor')
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageTableDataContributorId)
    principalId: userAssignedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource roleAssignmentAppInsights 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(subscription().id, applicationInsights.id, userAssignedIdentity.id, 'Monitoring Metrics Publisher')
  scope: applicationInsights
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', monitoringMetricsPublisherId)
    principalId: userAssignedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource monitoringActionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = if (enableAlerts) {
  name: 'functions-alerts-${suffix}'
  location: 'global'
  properties: {
    enabled: true
    groupShortName: 'fn${take(suffix, 10)}'
    emailReceivers: empty(alertEmailAddress) ? [] : [
      {
        name: 'primaryEmail'
        emailAddress: alertEmailAddress
        useCommonAlertSchema: true
      }
    ]
    armRoleReceivers: [
      {
        name: 'ownerRoleReceiver'
        roleId: '8e3af657-a8ff-443c-a75c-2fe8c4bcb635'
        useCommonAlertSchema: true
      }
    ]
  }
}

resource outOfMemoryAlert 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (enableAlerts) {
  name: 'functions-oom-alert-${suffix}'
  location: location
  properties: {
    displayName: 'Functions OutOfMemory signals'
    description: 'OutOfMemory signals detected in Functions telemetry.'
    enabled: true
    scopes: [
      logAnalyticsWorkspace.id
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT5M'
    severity: 2
    autoMitigate: true
    criteria: {
      allOf: [
        {
          query: 'union isfuzzy=true AppExceptions, AppTraces | where TimeGenerated > ago(5m) | where tostring(column_ifexists("Message", "")) has "OutOfMemory" or tostring(column_ifexists("OuterMessage", "")) has "OutOfMemory" or tostring(column_ifexists("ExceptionType", "")) has "OutOfMemory" | project TimeGenerated'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        monitoringActionGroup.id
      ]
      customProperties: {
        category: 'OutOfMemory'
      }
    }
  }
}

resource hostDrainSpikeAlert 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (enableAlerts) {
  name: 'functions-host-drain-alert-${suffix}'
  location: location
  properties: {
    displayName: 'Functions host drain spike'
    description: 'Host drain endpoint spikes detected.'
    enabled: true
    scopes: [
      logAnalyticsWorkspace.id
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT10M'
    severity: 2
    autoMitigate: true
    criteria: {
      allOf: [
        {
          query: 'AppRequests | where TimeGenerated > ago(10m) | where Name has "/admin/host/drain" | project TimeGenerated'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 20
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        monitoringActionGroup.id
      ]
      customProperties: {
        category: 'HostDrainSpike'
      }
    }
  }
}

resource failedExecutionAlert 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (enableAlerts) {
  name: 'functions-failed-execution-alert-${suffix}'
  location: location
  properties: {
    displayName: 'Functions failed executions'
    description: 'Failed function executions detected in request telemetry.'
    enabled: true
    scopes: [
      logAnalyticsWorkspace.id
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT5M'
    severity: 2
    autoMitigate: true
    criteria: {
      allOf: [
        {
          query: 'AppRequests | where TimeGenerated > ago(5m) | where Success == false | project TimeGenerated'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 5
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        monitoringActionGroup.id
      ]
      customProperties: {
        category: 'FailedExecution'
      }
    }
  }
}

// Hourly pipeline miss (AppRequests): timer fires ~:03 UTC; allow until :20 of the next hour
// before declaring the previous full UTC hour a miss (pipeline finish + ingestion lag).
// Window PT2H so evaluations at :20–:59 still include the full previous hour [H-1:00, H:00).
// Fires when neither successful orchestration:HourlyOrchestration nor activity:Indexer
// appears for AppRoleName indexer-${suffix}. See docs/indexing-app-insights-queries.md.
// bin(..., 1h) is equivalent to startofhour(); scheduled-query rule validation rejects startofhour.
// Use join() of single-quoted strings so ${suffix} interpolates (''' multiline strings do not).
var indexerHourlyMissAlertQuery = join([
  'let hourStart = bin(ago(1h), 1h);'
  'let hourEnd = hourStart + 1h;'
  'AppRequests'
  '| where TimeGenerated between (hourStart .. hourEnd)'
  '| where AppRoleName == "indexer-${suffix}"'
  '| where Success == true'
  '| where Name startswith "orchestration:HourlyOrchestration" or Name == "activity:Indexer"'
  '| summarize SuccessfulSignals = count()'
  '| extend ReadyToJudge = datetime_part("minute", now()) >= 20'
  '| where ReadyToJudge and SuccessfulSignals == 0'
  '| project TimeGenerated = hourStart'
], '\n')

resource indexerHourlyAppRequestsMissAlert 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (enableAlerts) {
  name: 'functions-hourly-apprequests-miss-alert-${suffix}'
  location: location
  properties: {
    displayName: 'Indexer hourly AppRequests miss'
    description: 'No successful HourlyOrchestration or Indexer AppRequests for the previous full UTC hour (judged from :20 UTC onward). Uses AppRequests only — not AppTraces.'
    enabled: true
    scopes: [
      logAnalyticsWorkspace.id
    ]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT2H'
    severity: 2
    autoMitigate: true
    criteria: {
      allOf: [
        {
          query: indexerHourlyMissAlertQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        monitoringActionGroup.id
      ]
      customProperties: {
        category: 'HourlyAppRequestsMiss'
      }
    }
  }
}

// The daily cap stops billable ingestion until the workspace's reset hour. The over-quota record is still written, so
// this rule can see it (#2125). One email per stop: the record leaves the window after an hour, the mute covers repeats,
// and there is no "resolved" message, because the rule going quiet does not mean logging has resumed.
resource dailyCapReachedAlert 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (enableAlerts) {
  name: 'functions-daily-cap-alert-${suffix}'
  location: location
  properties: {
    displayName: 'Logging stopped: daily cap reached'
    description: 'The Log Analytics workspace reached its daily cap. No logs are collected until the workspace reset hour, and the other log alerts cannot fire until then.'
    enabled: true
    scopes: [
      logAnalyticsWorkspace.id
    ]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT1H'
    severity: 2
    autoMitigate: false
    muteActionsDuration: 'PT6H'
    criteria: {
      allOf: [
        {
          query: '_LogOperation | where Category =~ "Ingestion" | where Detail contains "OverQuota"'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        monitoringActionGroup.id
      ]
      customProperties: {
        category: 'DailyCapReached'
      }
    }
  }
}

// X refuses every post once credits run out or the account is usage-capped, and the hourly run only logs it (#2217).
// The alert stays fired while the refusals go on, so one email covers the episode; it resolves, and can fire again,
// once no refusal has been logged for a while. The window spans hours in which there was nothing to post.
resource xPostingRefusedAlert 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (enableAlerts) {
  name: 'functions-x-refused-alert-${suffix}'
  location: location
  properties: {
    displayName: 'X is refusing posts: out of credits or usage-capped'
    description: 'X refused a post because credits have run out or the account is usage-capped. Nothing more is posted until X accepts posts again.'
    enabled: true
    scopes: [
      logAnalyticsWorkspace.id
    ]
    evaluationFrequency: 'PT1H'
    windowSize: 'PT6H'
    severity: 2
    autoMitigate: true
    criteria: {
      allOf: [
        {
          query: 'AppTraces | where Message startswith "X credits depleted" or tostring(Properties.Reason) startswith "X credits depleted"'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        monitoringActionGroup.id
      ]
      customProperties: {
        category: 'XPostingRefused'
      }
    }
  }
}

// Errors on the staged submit paths (#1687). A per-URL attach that failed is a warning. An error logged with an exception arrives in AppExceptions,
// where the record's message is the exception's own and the log template is in Properties.OriginalFormat, so match the template first.
resource stagedSubmissionErrorAlert 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (enableAlerts) {
  name: 'functions-staged-error-alert-${suffix}'
  location: location
  properties: {
    displayName: 'Staged submission errors'
    description: 'Errors while staging, committing, approving or converting staged submissions.'
    enabled: true
    scopes: [
      logAnalyticsWorkspace.id
    ]
    evaluationFrequency: 'PT1H'
    windowSize: 'PT1H'
    severity: 2
    autoMitigate: true
    criteria: {
      allOf: [
        {
          query: 'union isfuzzy=true AppTraces, AppExceptions | extend Template = tostring(Properties.OriginalFormat), Category = tostring(Properties.CategoryName), Rendered = tostring(column_ifexists("Message", "")) | extend Text = coalesce(Template, tostring(Properties.FormattedMessage), Rendered) | where (SeverityLevel >= 3 and (Text startswith "Staged commit " or Text startswith "Bulk staged " or Text startswith "Failure staging " or Text startswith "Staged conversion failed" or Category startswith "RedditPodcastPoster.UrlSubmission.Staging." or Category endswith ".StagedSubmissionSearchUploader")) or (Text startswith "Staged commit " and (tostring(Properties.Outcome) == "Failed" or Rendered has "was Failed"))'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        monitoringActionGroup.id
      ]
      customProperties: {
        category: 'StagedSubmissionError'
      }
    }
  }
}

var storageAccountName = storage.name
var applicationInsightsConnectionString = applicationInsights.properties.ConnectionString
var userAssignedIdentityId = userAssignedIdentity.id
var userAssignedIdentityClientId = userAssignedIdentity.properties.clientId

var discoverScheduleDisabled = disableScheduledFunctions ? {
  'AzureWebJobs.DiscoveryTrigger.Disabled': '1'
  'AzureWebJobs.DiscoveryReviewOverdue.Disabled': '1'
} : {}
var indexerScheduleDisabled = disableScheduledFunctions ? {
  'AzureWebJobs.Hourly.Disabled': '1'
  'AzureWebJobs.HourlyCatchUp.Disabled': '1'
  'AzureWebJobs.HalfHourly.Disabled': '1'
  'AzureWebJobs.D1SearchReconcile.Disabled': '1'
  'AzureWebJobs.SearchSuggestionsPublish.Disabled': '1'
  'AzureWebJobs.YouTubeQuotaReport.Disabled': '1'
} : {}

var discoverScorer = {
    discover__scorer__Enabled: 'true'
    discover__scorer__BlobStorageAccountName: storageAccountName
    discover__scorer__BlobContainerName: 'discovery-models'
    discover__scorer__BlobPrefix: 'current'
    discover__scorer__AutoHideThreshold: '0.05'
}

module apiFunction 'function.bicep' = {
  name: '${deployment().name}-api'
  params: {
    name: 'api'
    location: location
    applicationInsightsConnectionString: applicationInsightsConnectionString
    storageAccountName: storageAccountName
    storageUrl: '${storage.properties.primaryEndpoints.blob}api-deployment'
    runtime: runtime
    runtimeVersion: '11.0'
    suffix: suffix
    publicNetworkAccess: true
    instanceMemoryMB: 2048
    appSettings: union({
        Logging__LogLevel__Api: 'Information'
        // Explicit: OptionsValidationException if missing after code that binds TitleCasingRules.
        cosmosdb__TitleCasingRulesContainer: 'TitleCasingRules'
    }, apiSettings)
    userAssignedIdentityId: userAssignedIdentityId
    userAssignedIdentityClientId: userAssignedIdentityClientId
  }
}

module discoveryFunction 'function.bicep' = {
  name: '${deployment().name}-discover'
  params: {
    name: 'discover'
    location: location
    applicationInsightsConnectionString: applicationInsightsConnectionString
    storageAccountName: storageAccountName
    storageUrl: '${storage.properties.primaryEndpoints.blob}discovery-deployment'
    runtime: runtime
    runtimeVersion: '11.0'
    suffix: suffix
    publicNetworkAccess: false
    instanceMemoryMB: 2048
    appSettings: union({
        Logging__LogLevel__Discovery: 'Information'
        cosmosdb__TitleCasingRulesContainer: 'TitleCasingRules'
    }, discoverySettings, discoverScorer, discoverScheduleDisabled)
    userAssignedIdentityId: userAssignedIdentityId
    userAssignedIdentityClientId: userAssignedIdentityClientId
  }
}

module indexerFunction 'function.bicep' = {
  name: '${deployment().name}-indexer'
  params: {
    name: 'indexer'
    location: location
    applicationInsightsConnectionString: applicationInsightsConnectionString
    storageAccountName: storageAccountName
    storageUrl: '${storage.properties.primaryEndpoints.blob}indexer-deployment'
    runtime: runtime
    runtimeVersion: '11.0'
    suffix: suffix
    publicNetworkAccess: false
    instanceMemoryMB: 2048
    appSettings: union({
        Logging__LogLevel__Indexer: 'Information'
        cosmosdb__TitleCasingRulesContainer: 'TitleCasingRules'
    }, indexerSettings, indexerScheduleDisabled)
    userAssignedIdentityId: userAssignedIdentityId
    userAssignedIdentityClientId: userAssignedIdentityClientId
  }  
}
