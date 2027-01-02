param location string
param cosmosAccountName string

resource cosmosDbAccount 'Microsoft.DocumentDB/databaseAccounts@2025-05-01-preview' = {
  name: cosmosAccountName
  location: location
  kind: 'GlobalDocumentDB'
  tags: {
    defaultExperience: 'Core (SQL)'
  }
  identity: {
    type: 'None'
  }
  properties: {
    databaseAccountOfferType: 'Standard'
    capacityMode: 'Serverless'
    publicNetworkAccess: 'Enabled'
    enableAutomaticFailover: false
    enableMultipleWriteLocations: false
    isVirtualNetworkFilterEnabled: false
    virtualNetworkRules: []
    disableKeyBasedMetadataWriteAccess: false
    enableFreeTier: false
    enableAnalyticalStorage: false
    analyticalStorageConfiguration: {
      schemaType: 'WellDefined'
    }
    createMode: 'Default'
    enableMaterializedViews: false
    enablePartitionMerge: false
    enableBurstCapacity: false
    enablePriorityBasedExecution: false
    networkAclBypass: 'None'
    networkAclBypassResourceIds: []
    disableLocalAuth: false
    minimalTlsVersion: 'Tls12'
    defaultIdentity: 'FirstPartyIdentity'
    enableAllVersionsAndDeletesChangeFeed: false
    enablePerRegionPerPartitionAutoscale: false
    diagnosticLogSettings: {
      enableFullTextQuery: 'None'
    }
    // #1952: Continuous 7-day (no backup-storage charge). Periodic -> Continuous is one-way.
    // Continuous30Days is billed and is the default if tier is omitted, so the tier stays explicit.
    backupPolicy: {
      type: 'Continuous'
      continuousModeProperties: {
        tier: 'Continuous7Days'
      }
    }
    consistencyPolicy: {
      defaultConsistencyLevel: 'Session'
      maxIntervalInSeconds: 5
      maxStalenessPrefix: 100
    }
    locations: [
      {
        locationName: location
        failoverPriority: 0
        isZoneRedundant: false
      }
    ]
    cors: []
    capabilities: []
    ipRules: []
  }
}

resource database 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases@2023-04-15' = {
  parent: cosmosDbAccount
  name: 'cultpodcasts-db'
  properties: {
    resource: {
      id: 'cultpodcasts-db'
    }
  }
}

// The playable containers (#1937). Every path is indexed as before, except the audit log: nothing queries it, and an
// uncapped log would make every write pay to index it. _etag is excluded by the default policy too.
var playableIndexingPolicy = {
  indexingMode: 'consistent'
  automatic: true
  includedPaths: [
    { path: '/*' }
  ]
  excludedPaths: [
    { path: '/auditLog/*' }
    { path: '/"_etag"/?' }
  ]
}

resource podcastsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'Podcasts'
  properties: {
    resource: {
      id: 'Podcasts'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

resource episodesContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'Episodes'
  properties: {
    resource: {
      id: 'Episodes'
      partitionKey: {
        paths: ['/podcastId']
        kind: 'Hash'
      }
      indexingPolicy: playableIndexingPolicy
    }
    options: {}
  }
}

resource tvShowsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'TvShows'
  properties: {
    resource: {
      id: 'TvShows'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

resource tvShowEpisodesContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'TvShowEpisodes'
  properties: {
    resource: {
      id: 'TvShowEpisodes'
      partitionKey: {
        paths: ['/tvShowId']
        kind: 'Hash'
      }
      indexingPolicy: playableIndexingPolicy
    }
    options: {}
  }
}

resource filmsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'Films'
  properties: {
    resource: {
      id: 'Films'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      indexingPolicy: playableIndexingPolicy
    }
    options: {}
  }
}

resource newsOrganisationsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'NewsOrganisations'
  properties: {
    resource: {
      id: 'NewsOrganisations'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

resource newsShowsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'NewsShows'
  properties: {
    resource: {
      id: 'NewsShows'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

// News podcasts (ADR 0008), partitioned like Podcasts. No TTL: durable catalogue data. Serverless account: no standing
// RU cost.
resource newsPodcastsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'NewsPodcasts'
  properties: {
    resource: {
      id: 'NewsPodcasts'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

resource newsReportsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'NewsReports'
  properties: {
    resource: {
      id: 'NewsReports'
      partitionKey: {
        paths: ['/newsOrganisationId']
        kind: 'Hash'
      }
      indexingPolicy: playableIndexingPolicy
    }
    options: {}
  }
}

resource lookupContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'LookUps'
  properties: {
    resource: {
      id: 'LookUps'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      // Opt-in TTL: items expire only when they set their own `ttl`. Kind-transfer markers use this;
      // other LookUps docs omit `ttl` and never expire.
      defaultTtl: -1
    }
    options: {}
  }
}

// File-key uniqueness (ADR 0005 / #1307). Opt-in TTL (defaultTtl -1): uncommitted leases set a 1d `ttl`;
// committed claims use ttl -1 and accumulate forever (durable uniqueness). Explicit delete only for
// compensation (e.g. kind-transfer) — not scheduled purge of committed rows.
resource fileKeyClaimsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'FileKeyClaims'
  properties: {
    resource: {
      id: 'FileKeyClaims'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

resource titleCasingRulesContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'TitleCasingRules'
  properties: {
    resource: {
      id: 'TitleCasingRules'
      partitionKey: {
        paths: ['/language']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

resource pushSubscriptionsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'PushSubscriptions'
  properties: {
    resource: {
      id: 'PushSubscriptions'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

// Index miss memory (#1558): one doc per podcast (id = podcast Guid). Opt-in TTL enabled; v1 items omit ttl.
resource episodeLookupMissesContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'EpisodeLookupMisses'
  properties: {
    resource: {
      id: 'EpisodeLookupMisses'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

// Parent merge (#1921, docs/merge-podcasts-command-design.md): job status (7-day per-item ttl) and the rows saved before
// a merge writes (90-day per-item ttl, partitioned by merge id). The saved document is not indexed.
resource parentMergeJobsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'ParentMergeJobs'
  properties: {
    resource: {
      id: 'ParentMergeJobs'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

resource parentMergeBackupsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'ParentMergeBackups'
  properties: {
    resource: {
      id: 'ParentMergeBackups'
      partitionKey: {
        paths: ['/mergeId']
        kind: 'Hash'
      }
      defaultTtl: -1
      indexingPolicy: {
        indexingMode: 'consistent'
        includedPaths: [{ path: '/*' }]
        excludedPaths: [{ path: '/document/*' }]
      }
    }
    options: {}
  }
}

// Curator-facing podcast kind-transfer job status (#1665): one doc per source podcast (id = ParentKindTransferJob.IdFor).
// Opt-in TTL (defaultTtl -1): every job document carries its own 7-day `ttl` (604800 s), refreshed on each write.
// Dedicated container so short-lived operational status stays out of LookUps. The single-flight lock marker
// (ParentKindTransferLock) deliberately stays in LookUps.
resource parentKindTransferJobsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'ParentKindTransferJobs'
  properties: {
    resource: {
      id: 'ParentKindTransferJobs'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

// Durable backlog-confirm job status (#1668): one doc per podcast (id = BacklogConfirmJob.IdFor, which is also the
// jobId the API returns). Opt-in TTL (defaultTtl -1): every job document carries its own 7-day `ttl` (604800 s),
// refreshed on each progress write. Dedicated container (not LookUps) so short-lived resumable operational state stays
// out of lookups, backups, DatabasePublisher and search. Serverless account: no standing RU cost.
resource backlogConfirmJobsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'BacklogConfirmJobs'
  properties: {
    resource: {
      id: 'BacklogConfirmJobs'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

// Discovery identity holds (#1703): one doc per held discovery result (id = the discovery result id), an ambiguous
// shared-channel YouTube video waiting for a curator to choose a podcast. Opt-in TTL (defaultTtl -1): each hold
// carries its own `ttl` (Open 30 days, Resolved/Dismissed 7 days), set by the store on every write. Dedicated
// container (not LookUps) so operational curator state stays out of lookups, backups, DatabasePublisher, PublishR2
// and search. Serverless account: no standing RU cost.
resource discoveryIdentityHoldsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'DiscoveryIdentityHolds'
  properties: {
    resource: {
      id: 'DiscoveryIdentityHolds'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

// Late uploads held for a person (#2308): one doc per held upload (id = the id it takes if added). Opt-in TTL
// (defaultTtl -1): undecided holds and "do not add" decisions carry no `ttl`; other decisions expire after 30 days.
// Durable, so it is in CosmosDbDownloader backups. Serverless account: no standing RU cost.
resource lateUploadHoldsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'LateUploadHolds'
  properties: {
    resource: {
      id: 'LateUploadHolds'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

// Ephemeral backlog-index preview hand-off (#1656): header + episode chunks per podcast, each carrying
// a 10-minute Cosmos `ttl` (600 s). Dedicated container so ephemeral operational state stays out of LookUps.
resource indexPreviewHandoffsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'IndexPreviewHandoffs'
  properties: {
    resource: {
      id: 'IndexPreviewHandoffs'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

// Short-lived per-URL claims that make staging a link atomic (#1698): a conditional create before the staged
// document is saved (409 = another call holds the link). Items carry a short per-item `ttl`; defaultTtl -1 turns
// per-item TTL on. TTL needs indexing, so the policy is consistent with every path excluded: claims are only point-read, created and
// deleted by id. Kept out of backups, DatabasePublisher and search. Idempotent on re-provision.
resource stagedSubmissionClaimsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'StagedSubmissionClaims'
  properties: {
    resource: {
      id: 'StagedSubmissionClaims'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
      indexingPolicy: {
        indexingMode: 'consistent'
        automatic: true
        excludedPaths: [
          { path: '/*' }
        ]
      }
    }
    options: {}
  }
}

// Staged submits (#1211 / #1679): one doc per pending submit (partition /id). Opt-in TTL
// (defaultTtl -1): the repository sets per-item ttl from state (pending 14 days, committed /
// discarded 7 days). The account is Serverless (capacityMode: Serverless) and every other
// container uses options: {} — no provisioned or shared-throughput RU is reserved, so this
// container adds no standing RU cost; Serverless bills only consumed request units.
// Indexing covers the cross-partition queries (active-by-normalisedUrl, by state, by
// submitter, pending-list createdAt / source). Scraped / guess / commit / owner payloads are
// excluded so large descriptions and identity candidates are not written into the index.
// Idempotent: a second provision of the same resource and properties is a no-op.
resource stagedSubmissionsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'StagedSubmissions'
  properties: {
    resource: {
      id: 'StagedSubmissions'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
      indexingPolicy: {
        indexingMode: 'consistent'
        automatic: true
        includedPaths: [
          { path: '/state/?' }
          { path: '/normalisedUrls/*' }
          { path: '/submitter/subject/?' }
          { path: '/createdAt/?' }
          { path: '/source/?' }
        ]
        excludedPaths: [
          { path: '/*' }
        ]
      }
    }
    options: {}
  }
}

resource subjectsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'Subjects'
  properties: {
    resource: {
      id: 'Subjects'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

// People: case-insensitive name uniqueness via persisted nameKey (trimmed + lower-invariant).
// UniqueKeyPolicy can ONLY be set at container create time — it cannot be added/changed later.
// Cosmos unique keys are scoped to a logical partition. Partition on /type (ModelType.Person)
// so all Person docs share one partition and /nameKey uniqueness is container-wide.
resource peopleContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'People'
  properties: {
    resource: {
      id: 'People'
      partitionKey: {
        paths: ['/type']
        kind: 'Hash'
      }
      uniqueKeyPolicy: {
        uniqueKeys: [
          {
            paths: [
              '/nameKey'
            ]
          }
        ]
      }
    }
    options: {}
  }
}

resource discoveryContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'Discovery'
  properties: {
    resource: {
      id: 'Discovery'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

resource discoverySubmissionsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'DiscoverySubmissions'
  properties: {
    resource: {
      id: 'DiscoverySubmissions'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
    }
    options: {}
  }
}

// Opt-in TTL: bookActivity sets item `ttl` (initiate 2d / complete 7d — ActivityBookingTtl).
// Items without `ttl` (legacy stock) never expire; do not bulk-delete without explicit apply.
resource activityContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
  parent: database
  name: 'Activity'
  properties: {
    resource: {
      id: 'Activity'
      partitionKey: {
        paths: ['/id']
        kind: 'Hash'
      }
      defaultTtl: -1
    }
    options: {}
  }
}

resource bookActivity 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers/storedProcedures@2023-04-15' = {
  parent: activityContainer
  name: 'bookActivity'
  properties: {
    resource: {
      id: 'bookActivity'
      body: '''function bookActivity(req) {
    var context= getContext();
    var collection = context.getCollection();
    var collectionLink = collection.getSelfLink();
    const initiate= "initiate", complete= "complete", type= "Activity";
    // Keep in sync with Azure.ActivityBookingTtl (Cloud/Azure/ActivityBookingTtl.cs).
    const initiateTtlSeconds = 172800;
    const completeTtlSeconds = 604800;
    var isAccepted = collection.queryDocuments(
        collection.getSelfLink(),
        "SELECT * FROM root r where r.type='"+type+"' and r.id='"+req.id+"'",
        function (err, feed, options) {
            if (err) throw err;
            if (!feed || !feed.length) {
                if (req.status != initiate) {
                    throw new Error('No matching Activity Found for status not-initiate: '+JSON.stringify(req));
                }
                var response = context.getResponse();
                var options = { disableAutomaticIdGeneration: false };
                var doc= {
                    id: req.id,
                    status: req.status,
                    type: type,
                    operationType: req.operationType,
                    ttl: initiateTtlSeconds
                };
                var isAccepted = collection.createDocument(
                    collectionLink,
                    doc,
                    options,
                    function (err, newDoc) {
                        if (err) throw new Error('Error: ' + err.message);
                        context.getResponse().setBody(newDoc);
                    }
                );
                response.setBody('no docs found');
            }
            else {
                var response = context.getResponse();
                if (feed.length > 1) {
                    throw new Error('Duplicate Activities: '+JSON.stringify(feed));
                } else {
                    var doc= feed[0];
                    if (doc.status === initiate) {
                        if (req.status == complete) {
                            doc.status= req.status;
                            doc.ttl = completeTtlSeconds;
                            collection.replaceDocument(doc._self, doc, function (err, updatedDoc) {
                                if (err) throw new Error("Error: " + err.message);
                                context.getResponse().setBody(updatedDoc);
                            });
                        } else if (req.status == initiate) {
                            throw new Error('Activity Already Initiate: '+JSON.stringify(req));
                        } else {
                            throw new Error('Unrecognised incoming status: '+JSON.stringify(req));
                        }
                    } else if (doc.status=== complete) {
                        throw new Error('Activity Already Complete: '+JSON.stringify(doc));
                    } else {
                        throw new Error('Unrecognised status: '+JSON.stringify(doc));
                    }
                }
            }
        }
    );
    if (!isAccepted) throw new Error('The query was not accepted by the server.');
} '''
    }
  }
}

resource concatenateArray 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers/userDefinedFunctions@2023-04-15' = {
  parent: activityContainer
  name: 'concatenateArray'
  properties: {
    resource: {
      id: 'concatenateArray'
      body: '''function concatenateArray(arr) {
    return arr.join(", ");
}'''
    }
  }
}

resource joinTerms 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers/userDefinedFunctions@2023-04-15' = {
  parent: activityContainer
  name: 'joinTerms'
  properties: {
    resource: {
      id: 'joinTerms'
      body: '''function joinTerms(arr){
    return arr.map((x) => `«${x}»`).join(" ");
}'''
    }
  }
}
