# Applying an approved episode edit proposal (cultpodcasts/Api#603)

An admin or supervisor without `curate` cannot use the episode PATCH. The api Worker claims the proposal for them and
calls `POST api/proposal/{id}/apply` with their token and no body. The agreed contract is on
[cultpodcasts/Api#603](https://github.com/cultpodcasts/Api/issues/603#issuecomment-8268692170).

## Checks, all before writing

1. The caller is a person with `admin` or `supervise`, without `curate:supervised`. MCP-resource and
   client-credentials tokens are refused.
2. The proposal is read from `GET private/proposals/{id}` on the api Worker (`api__Endpoint`) with the Functions'
   managed identity. Nothing about it is taken from the caller, and there is no Auth0 fallback.
3. `claimedBy` is the caller.
4. The supervisor rule: `admin`; otherwise the caller is not the submitter and, when supervisors are named, is one.
5. The proposal is for an `episode` and changes only `title`, `description`, `searchTerms`, `subjects`, `ignored` or
   `removed`, within their limits.
6. The episode exists under the podcast, and every named field still holds its `before` value, read as the proposal
   read answers it.

The write goes through the episode update that PATCH uses, conditional on the ETag of the read the check was made on.

## Answers

The Worker records the outcome from the status.

| Status | When |
| --- | --- |
| 202, empty | written |
| 409 `status: stale`, `current` | a named field moved |
| 422 | the update was refused (a held split-off cannot be restored this way) |
| 400 | the proposal cannot be applied as it stands |
| 401 / 403 | not signed in, or a check on the caller failed |
| 404 | no approval in progress, or no such episode |
| 409 without `status` | the proposal or episode could not be read, or the episode kept changing |
| 500 | unknown: the write failed part-way |

## Set-up

The managed identity needs the Entra app role `Proposals.Read`
([steps](https://github.com/cultpodcasts/Api/blob/main/docs/entra-machine-writers.md)). Assign it at least a day before
deploying, as a token already issued does not gain it. Until then the answer is 409 and the proposal stays waiting.

Log prefix: `EpisodeProposalApply:`.
