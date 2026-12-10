-- #1706: podcast ids on D1 search documents (D1 only; no Azure AI Search change).
-- WRITTEN, NOT APPLIED. Do not run against any database until Jon approves the apply.
-- The FTS column list is unchanged (no shadow rebuild): these are plain lookup columns.
-- Nullable, no default: existing rows stay NULL until they are re-sent (hydrate, then an incremental reconcile
-- re-sends episodes whose podcast changed; a full reconcile compares modifiedAt only and does not re-send these).
-- Apply before the Api searchIndexDocSchema accepts the new keys (podcastSpotifyId, podcastYouTubeId) and before RPP sends them.
-- Migration number 0002 is a placeholder: renumber to the next free number in the Api repo's workers/search/migrations.

ALTER TABLE search_docs ADD COLUMN podcast_spotify_id TEXT;
ALTER TABLE search_docs ADD COLUMN podcast_youtube_id TEXT;
