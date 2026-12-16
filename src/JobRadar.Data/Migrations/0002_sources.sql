-- Tracked boards. status: 0 discovered, 1 active, 2 disabled. etag and last_modified are the
-- list's HTTP validators from the last complete run. created_at is UTC Unix seconds.
CREATE TABLE source (
    id INTEGER PRIMARY KEY,
    definition_id TEXT NOT NULL,
    board_key TEXT NOT NULL,
    display_name TEXT,
    status INTEGER NOT NULL DEFAULT 1 CHECK (status IN (0, 1, 2)),
    starred INTEGER NOT NULL DEFAULT 0 CHECK (starred IN (0, 1)),
    etag TEXT,
    last_modified TEXT,
    created_at INTEGER NOT NULL,
    UNIQUE (definition_id, board_key)
) STRICT;

-- One list run of a source. Times are UTC Unix seconds. stop_reason and failure hold the
-- fixed numbers of StopReason and FetchOutcome; failure is the first non-Ok outcome, if any.
CREATE TABLE fetch_run (
    id INTEGER PRIMARY KEY,
    source_id INTEGER NOT NULL REFERENCES source(id) ON DELETE CASCADE,
    started_at INTEGER NOT NULL,
    finished_at INTEGER NOT NULL,
    pages INTEGER NOT NULL,
    postings INTEGER NOT NULL,
    skipped INTEGER NOT NULL,
    complete INTEGER NOT NULL CHECK (complete IN (0, 1)),
    stop_reason INTEGER NOT NULL,
    failure INTEGER,
    status_code INTEGER
) STRICT;

CREATE INDEX fetch_run_source_finished ON fetch_run (source_id, finished_at);
