# Infrastructure not covered by Bicep or Terraform

Step 1 of [#1705](https://github.com/cultpodcasts/RedditPodcastPoster/issues/1705), repository part
([#2044](https://github.com/cultpodcasts/RedditPodcastPoster/issues/2044)). Compiled on 24 Dec 2026.

## How far to trust this

- **Source:** the files on `main` of `RedditPodcastPoster`, `Api`, `website` and `Shortner`, plus GitHub's own API for
  rulesets, environments and branch protection.
- **Not checked:** the Azure, Cloudflare, Auth0 and HCP accounts. Nothing here proves a resource still exists, or
  that there is no other one. Anything made by hand that no repository mentions is missing from this list.
- **Created:** "by hand" means no template or Terraform root in these repositories declares it. How it was really
  made (portal, dashboard, CLI) is only stated where a file says so.
- **Owner:** every account below is Jon's, so there is no owner column. "Managed by" says which repository or
  process looks after the resource today.

## What is already managed as code (do not move)

| Where | What |
|-------|------|
| `RedditPodcastPoster/Infrastructure/*.bicep` | Cosmos account, database, containers, stored procedure and functions; diagnostics; Function apps, plan, app settings, storage account, queues and blob container; Application Insights, Log Analytics workspace, alerts, action group; user-assigned identity and role assignments; subscription budget |
| `Api/infra/terraform/search/*` | D1 `cultpodcasts-search` and `cultpodcasts-search-preview`; Worker shells `search` and `search-preview` |
| `Api/infra/terraform/auth0/*` | Per tenant: the search-index writer (permission, role, M2M app, grant) and the MCP read and connector resources |

Wrangler configuration files declare Worker **bindings, variables and code**. They do not create or protect the
databases, buckets or namespaces they name, so those are listed below.

## Cloudflare

| Resource | Created / managed by | Holds state | If deleted | Recommendation |
|----------|----------------------|-------------|------------|----------------|
| D1 `cultpodcasts-api` | By hand; schema in `Api/migrations` | **Yes**: URL submissions, including IP, country and user agent | Submissions lost (D1 Time Travel does not cover a deleted database); `api` and `api-preview` share it | **Import** (first wave) |
| R2 bucket `content` | By hand; written by the RPP publishers, read by `api` and the website | **Yes**: published objects (`homepage`, `homepage-ssr`, `subjects`, `people`, `flairs`, `languages`, `discovery-info`, `search-suggestions`, sitemap files) | Site loses its published data until the publishers run again; which objects cannot be regenerated is unverified | **Import** (first wave) |
| KV `shortner` | By hand; written by `api` and by RPP (`ShortnerService`), read by `api` and `Shortner` | **Yes**: short links | Published short links stop working; rebuild not verified | **Import** (first wave) |
| KV `redirects` | By hand; written by RPP (`RedirectService`, through the api Worker, #2193), read by the website | **Yes**: renamed series and moved items | Old URLs stop redirecting | **Import** (first wave) |
| KV `Curated` | By hand | **Yes**: hero curation (also held by a Durable Object) | Fallback copy lost | **Import** (first wave) |
| KV `StreamMeta` and its preview namespace | By hand | Cache of streaming metadata | Re-fetched on demand | **Import** (first wave) |
| Durable Objects (profile, hero curation, discovery curation) | Wrangler migrations | **Yes**: profiles, curation | Lost with the class or Worker | **Leave** (wrangler owns class migrations) |
| Worker `api` | Workers Builds from `main` (connected in the dashboard) | Owns the Durable Objects | Site's API down; profile data lost | **Import the shell only**, as for `search` |
| Worker `api-preview` and `api-preview.cultpodcasts.com` | Workers Builds; custom domain from `wrangler.jsonc` | Preview Durable Objects | Previews down | **Import the shell only** |
| Workers `streaming-scrape-us`, `streaming-scrape-us-preview` | Manual `npm run deploy:scrape-us*`; Builds state unverified | No | Streaming prepare for US sources fails | **Import the shell only** |
| Worker `shortner` and `s.cultpodcasts.com` | Manual `wrangler deploy`; no route in its config, so the domain was attached by hand | No (uses KV `shortner`) | Short links down | **Import** Worker shell and domain |
| Pages project `website` (`cultpodcasts.com`) | Dashboard Git integration; variables and secrets set there | No | Site down until recreated, including variables | **Import** (late: highest blast radius) |
| Pages project `flix` (`flix.cultpodcasts.com` redirect) | Dashboard; parked on purpose | No | Old links stop redirecting | **Decide**: keep parked and import, or replace with a redirect rule and retire |
| Zone `cultpodcasts.com`: DNS records (includes `api`, the Auth0 custom domains) | By hand | Configuration | Site, API and sign-in down | **Import** (own stack, after a live export) |
| Zone settings: Bot Fight Mode, WAF and cache rules, TLS | Dashboard | Configuration | Protection or behaviour changes | **Import** rules that exist; unknown until listed |
| Workers Builds connections and build variables (`NODE_AUTH_TOKEN`) | Dashboard | Secret | Deploys stop | **Leave** (document; provider support to be checked) |
| Worker and Pages secrets | `wrangler secret put` / dashboard | Secrets | Features fail | **Leave**: never put secret values in Terraform state |
| Analytics Engine datasets, rate limiters, Browser Rendering | Declared in wrangler config | Analytics history | Recreated on deploy | **Leave** |
| R2 bucket `data` | By hand; bound to `api` | Data for `/search` leech handling, which is switched off in the code (`leechHandlingActive = false`); nothing else in these repositories reads or writes it | Nothing today; leech handling could not be switched back on without it | **Decide** (D8): retire, or import last |
| Demo Worker `search-demo`, D1 `search-demo-db` and custom domain `search-demo.cultpodcasts.com` | `wrangler` config on the `Api` branch `cursor/search-d1-demo-0b84` (search platform trial; `workers.dev` is on too) | Demo copy only | Nothing in production depends on it | **Retire**, if still present: Worker, domain and database |

### Hand-made Cloudflare credentials

Names and kinds only. All are made by hand in the Cloudflare dashboard. Whether each still exists, and its real
scope, is unverified.

| Name | Kind | Kept in | Used by | Recommendation |
|------|------|---------|---------|----------------|
| `Cloudflare-KVApiToken` (app setting `cloudflare__KVApiToken`) | API token for KV | Azure Key Vault | RPP Functions and console apps: short links | **Leave**; record scope and expiry |
| `Cloudflare-R2AccessKey`, `Cloudflare-R2SecretKey` | R2 access key pair | Azure Key Vault | RPP publishers writing to R2 | **Leave**; record which buckets it can write |
| `TF_PLAN_CLOUDFLARE_API_TOKEN` | API token, D1 and Workers Scripts read | `Api` repository secret | Terraform plan | **Leave** (bootstrap) |
| `TF_APPLY_CLOUDFLARE_API_TOKEN` | API token, D1 and Workers Scripts edit | `Api` environment `cloudflare-production` | Terraform apply and deploy | **Leave** (bootstrap); new stacks need wider scope |
| `TF_PREVIEW_CLOUDFLARE_API_TOKEN` | API token, D1 and Workers Scripts edit | `Api` environment `cloudflare-preview` | Preview stack | **Leave** (bootstrap) |
| `cfAnalyticsReadToken` | API token, Account Analytics read | Worker secret on `api` and `api-preview` | Search shadow soak page | **Leave**; retire after the soak |
| `CLOUDFLARE_API_TOKEN` | Broader API token, named in an `Api` workflow comment | `Api` repository secret, if it still exists | No workflow reads it | **Retire**, if it exists and nothing else uses it |

Personal `wrangler` and `cf` sign-ins (for example the cache purge in [api-cache-purge.md](api-cache-purge.md))
are not listed.

## Azure (outside the Bicep templates)

| Resource | Created / managed by | Holds state | If deleted | Recommendation |
|----------|----------------------|-------------|------------|----------------|
| Resource groups (deployment, database, management) | By hand; names are GitHub secrets | Container | Everything inside is deleted | **Leave** (bootstrap) |
| Key Vault `cultpodcasts-deployment` and its secrets | By hand; secrets set with `az keyvault secret set` | **Yes**: every provider key | Provision fails; keys must be reissued | **Leave the secrets**; decide where the vault itself lives |
| Azure AI Search service | By hand; index, datasources and indexers made by `CreateSearchIndex` | Rebuildable from Cosmos | Live search down | **Leave**: it goes when search moves to D1 |
| GitHub deployment identity (app registration or identity with federated credential, and its role assignments) | By hand | Configuration | No provision or deploy | **Leave** (bootstrap) or import: decide |
| Entra app registration `cultpodcasts-api-worker` and its two app roles | Script in `Api/docs/entra-machine-writers.md` | Configuration | Functions' managed-identity calls rejected | **Import** (`azuread` provider) |

Blob and queue **contents** (for example the discovery scorer model) are data, not infrastructure.

## Auth0 (outside Terraform, per tenant)

| Resource | Holds state | If deleted | Recommendation |
|----------|-------------|------------|----------------|
| The tenants and their custom domains (`auth`, `auth-staging`) | **Yes**: users | Sign-in gone; users lost | **Leave** the tenant; import the custom domain |
| Api resource server `https://api.cultpodcasts.com/` (Terraform adds scopes only) and its other permissions | Configuration | Every authenticated call fails | **Import**, with `prevent_destroy` |
| Website and Functions applications, M2M apps, grants | Client ids and secrets | Sign-in or Function calls fail; new secrets needed | **Import** |
| Roles (curator, admin and so on) and user assignments | **Yes** (assignments) | People lose access | **Import** roles; **leave** user assignments |
| Actions, connections, attack protection, tenant settings | Configuration | Sign-in behaviour changes | Unknown until listed |
| The `terraform-cultpodcasts-*` management apps | Secret | Terraform cannot run | **Leave** (bootstrap, by design) |

## GitHub and HCP

| Resource | State today | Recommendation |
|----------|-------------|----------------|
| Branch protection on `main` | On for `RedditPodcastPoster`, `Api`, `website`; off for `Shortner` | **Import** (`github` provider), if wanted |
| Rulesets | None listed | None to do |
| Environments | `RedditPodcastPoster`: `Production`, `copilot`; `Api`: `cloudflare-preview`, `cloudflare-production`; `website`, `Shortner`: none listed | **Import** with their protection rules |
| Actions secrets and variables, project board | Set by hand | **Leave** secrets |
| HCP Terraform organisation `cultpodcasts` and its four workspaces | By hand (`Api/infra/terraform` READMEs) | **Leave** (bootstrap) |

Third-party developer accounts and API keys (Reddit, X, Bluesky, YouTube, Spotify, TMDB, TheTVDB, Google Play,
Apple) are not infrastructure in this sense and are not listed.

## Suggested stack order

1. Cloudflare data stores: D1 `cultpodcasts-api`, R2 `content` and KV. Imports change nothing and `prevent_destroy` protects
   state that has none today.
2. Worker shells, reusing the pattern of `modules/search-stack`.
3. Auth0 Api, applications and roles.
4. Zone and DNS.
5. Pages, GitHub settings and the Entra app registration.

## Open decisions for Jon

| # | Question | Recommendation |
|---|----------|----------------|
| D1 | Who lists the live accounts to confirm this table? Either Jon exports the lists (Cloudflare, Azure, Auth0), or an agent gets explicit permission for named read-only list calls. | Permission for read-only list calls, with no secret reads |
| D2 | Should all stacks live in `Api/infra/terraform` (where the pattern, guard and environments are), even for resources other repositories use? | Yes |
| D3 | Is "no Bicep-managed resource moves" also the answer for new Azure resources, such as the Key Vault: Bicep, not Terraform? | Yes: Azure in Bicep, Cloudflare and Auth0 in Terraform. This narrows #1705's wording, so it needs a yes |
| D4 | Retire `search-demo`, its custom domain `search-demo.cultpodcasts.com` and `search-demo-db`? | Yes |
| D5 | Keep the parked `flix` Pages project? | Keep for now; import with Pages |
| D6 | Bring GitHub settings and HCP workspaces under Terraform? | GitHub branch protection and environments later; HCP stays by hand |
| D7 | Is the stack order above acceptable, data stores first? | Yes |
| D8 | Retire the R2 bucket `data` and the switched-off leech handling? | Keep until you decide the handling is not wanted; import it last |
