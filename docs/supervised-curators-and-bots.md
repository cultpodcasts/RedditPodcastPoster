# Setting up supervised curators, their supervisors and bots

For the person doing the setup in Auth0 and Terraform. A supervised curator curates Discovery, and nothing they submit is added until a supervisor applies it. A bot (an AI agent) does the same work through MCP with an account of its own.

The routes and rules are in [discovery-curation-api.md](discovery-curation-api.md). The Auth0 Terraform, the post-login action and the MCP server are in `cultpodcasts/Api` (`infra/terraform`, and `docs/mcp-connector-signin.md` there). Do the setup in each tenant you want it in. Do not write account names, emails or user ids into this repository.

## 1. Set up a supervised curator

### Web sign-in

| Give | Why |
| --- | --- |
| Role `SupervisedCurator` (`curate` and `curate:supervised`) | Opens `/discovery` and "My submissions". Submits are held. |
| Role `Curator` (optional) | Only if they also need the episode pages and the Curate menu. |

Do not give `admin` or `Supervisor`. A caller with `curate:supervised` is never treated as a supervisor, whatever else they hold, but `admin` still opens every other admin route. These web roles are managed in the Auth0 dashboard, not by Terraform.

Supervision covers Discovery submits and staged "Add". `curate` still lets them edit episodes, podcasts and subjects directly.

### Agent over MCP

| Give | Do not give |
| --- | --- |
| Role `MCP Supervised Curator` (`use:mcp`, `curate`, `curate:supervised` on the MCP API) | `MCP Connector` (it carries `admin` on the MCP API), `admin`, `Supervisor` |

An MCP token carrying `admin` or `supervise` is refused on the Discovery routes. The sign-in must be a person's sign-in with a user account; a machine (client-credentials) token is refused. Terraform creates `MCP Supervised Curator` and assigns it to nobody. You assign it by hand.

The connector settings are in [section 4](#4-enable-a-bot).

## 2. Name their supervisors

Set `app_metadata.supervisorIds` on the **supervised curator's** account: a list of the supervisors' Auth0 user ids.

```json
{
  "supervisorIds": ["auth0|<supervisor-user-id>", "google-oauth2|<another-supervisor-user-id>"]
}
```

- A supervisor's id is the `user_id` on their user page (Auth0 dashboard, User Management, Users).
- A person with several sign-ins that are not linked has one `user_id` for each. Use the id of the one they review with.
- Each named account also needs the `Supervisor` role (or `admin`).
- The `User-Roles` post-login action copies the list into the access token (claim `https://api.cultpodcasts.com/supervisors`).

## 3. All supervisors

Leave `supervisorIds` out, or make it an empty list. Any holder of `supervise` or `admin` can then review.

The action adds no claim unless the value is a non-empty list in which every entry is a string. Any other value therefore also means "any supervisor", so check the value after saving it. A list of well-formed but wrong ids is different: it names nobody, and only an admin can review.

### Who may review

- An admin may review any submission, their own included.
- A supervisor may never review their own submission, and reviews others only when the list is absent or names them.

### When a change takes effect

- Roles and `supervisorIds` reach the token at the next sign-in or token refresh. MCP access tokens last one hour.
- The supervisor list is stored on each submission when it is made. A change does not move submissions that are already held.

### Check it worked

1. The supervised curator submits. The answer is "held" (`Pending`), and the submission shows in their own submissions.
2. A named supervisor sees it in `/discovery-review`.
3. A supervisor who is not named does not.

## 4. Enable a bot

The worked example is supervised Discovery.

### Its identity

Give the bot its own Auth0 user account: not a person's account, and not a machine client. Give it only the roles the task needs, here `MCP Supervised Curator` alone, and set its supervisors as in section 2 if it should have particular ones.

### The connection

| Setting | Value |
| --- | --- |
| MCP server URL | `https://api.cultpodcasts.com/mcp` |
| Client | the pre-registered public PKCE client `mcp-connector` |
| Client id | Terraform output `mcp_connector_client_id`, or the application's page in Auth0 |
| Client secret | none; leave it blank |
| Scopes | `use:mcp curate curate:supervised offline_access` |
| Sign-in | the bot's user account, on a login connection enabled for `mcp-connector` |

- Set the scopes in the agent. The server's published metadata suggests `use:mcp admin`, which is not what this task uses.
- Tenant settings it relies on: **Resource Parameter Compatibility Profile** on (Settings, Advanced; set by hand), and RBAC with permissions in the access token on the MCP API (set by Terraform).
- Dynamic Client Registration stays off.
- The agent signs in again after 7 days without use, and at the latest after 30 days.
- The Discovery tools work only against production. Staging can show the sign-in and the tool list, but the backend refuses its token.

### Callback URL

The first connect fails until the agent's callback URL is registered. Auth0 reports the exact URL in the mismatch error (and in the tenant logs).

1. In `cultpodcasts/Api`, add it to `mcp_supervised_agent_callbacks`. Exact URLs only, no wildcards. The variable is declared in `infra/terraform/modules/auth0-mcp-read`, but the preview and production roots do not pass it yet: set it in the `module "mcp_read"` block of both (`mcp_read.tf`).
2. Open a pull request. It applies to staging from the pull request; production applies after merge, once approved.

Do not add it in the dashboard: the next apply removes it.

### What it can do

| Tool | What it does |
| --- | --- |
| `discovery_room` | Reads the open cards, a page at a time. |
| `discovery_submissions` | Reads the bot's own submissions. |
| `discovery_submit` | Submits a curation, or an empty round, **held for a supervisor**. |

There are no review, apply or merge tools, and no other tools. Nothing reaches the catalogue until a supervisor applies it.

Limits:

- At most 50 reports in one submit. If more are open, a submit naming them all is refused; clear older reports on the website first.
- A submit rejects every card of the reports it names that it does not accept, once a supervisor applies it.
- `idempotencyKey` is required (1 to 100 characters). Sending the same key again returns the submission already made.
- A note is at most 2,000 characters, with notes for at most 200 cards.
- 120 requests a minute, shared by everyone who signs in through `mcp-connector`.

### A connect prompt

Paste this to the bot, with the client id filled in. It asks for reads only.

```text
Add an MCP server with URL https://api.cultpodcasts.com/mcp.
Use OAuth client id <client id>, no client secret, PKCE, and scopes:
use:mcp curate curate:supervised offline_access
I will complete the sign-in with your own account.
Then list the tools. You should see discovery_room, discovery_submissions and discovery_submit only.
As a first check, call discovery_submissions and tell me what it returns.
Do not call discovery_submit until I ask you to.
```

If the sign-in fails with a callback mismatch, register the URL it shows (above) and try again.

### Turning it off

Remove the role, or block the account. Neither cancels an access token that has already been issued: it works until it expires, at most one hour. No new one can be obtained with the permissions. Submissions already held stay in the review queue.

## 5. Adding another task for a bot

Keep each task's permissions separate, so that a new task does not widen an existing one.

1. **Permission**: add the permission on the MCP API in Terraform. Do not reuse one that an existing bot role already holds.
2. **Role**: a new role holding `use:mcp` and only that task's permissions.
3. **Grant**: add the scopes to the `mcp-connector` user grant.
4. **MCP server** (`cultpodcasts/Api`): list the new tools and the exact routes they call, open to that permission set only. Do not add `curate` to `MCP_PERSON_ALLOWED_ROLES`, which opens the admin read tools.
5. **Backend** (this repository): the new route must accept the token explicitly and refuse extra rights. Do not put another task on `SupervisedDiscoveryHttpFunction`, which is for Discovery.
6. **Tests**: business rules on both sides that state what the sign-in reaches and that it reaches nothing else, as `DiscoveryMcpSignInRules` does here.
