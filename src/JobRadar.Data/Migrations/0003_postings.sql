-- Sanitized descriptions, stored once by content hash (16 bytes of SHA-256 of the binary form).
-- data is the codec's stored bytes.
CREATE TABLE description (
    hash BLOB PRIMARY KEY CHECK (length(hash) = 16),
    data BLOB NOT NULL
) STRICT, WITHOUT ROWID;

-- Every posting ever listed, by seen key: the first 8 bytes of SHA-256 over
-- "definition_id|board_key|source_job_id" as a little-endian integer. Days are UTC day numbers
-- (Unix seconds / 86400). A dismissal stays with the key, so it survives a repost.
CREATE TABLE seen (
    key INTEGER PRIMARY KEY,
    first_seen_day INTEGER NOT NULL,
    last_seen_day INTEGER NOT NULL,
    dismissed INTEGER NOT NULL DEFAULT 0 CHECK (dismissed IN (0, 1))
) STRICT;

-- A board's current postings. Times are UTC Unix seconds. closed_at is set only by a complete
-- run that no longer lists the posting. reposted marks one back after more than the grace period.
CREATE TABLE posting (
    id INTEGER PRIMARY KEY,
    source_id INTEGER NOT NULL REFERENCES source(id) ON DELETE CASCADE,
    seen_key INTEGER NOT NULL,
    source_job_id TEXT NOT NULL,
    title TEXT NOT NULL,
    listing_url TEXT NOT NULL,
    description_hash BLOB REFERENCES description(hash),
    first_seen_at INTEGER NOT NULL,
    last_seen_at INTEGER NOT NULL,
    closed_at INTEGER,
    reposted INTEGER NOT NULL DEFAULT 0 CHECK (reposted IN (0, 1)),
    pinned INTEGER NOT NULL DEFAULT 0 CHECK (pinned IN (0, 1)),
    UNIQUE (source_id, source_job_id)
) STRICT;

CREATE INDEX posting_seen_key ON posting (seen_key);
CREATE INDEX posting_source_closed ON posting (source_id, closed_at);
