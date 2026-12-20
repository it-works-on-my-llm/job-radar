-- Rule sets as installed, one row per version. Append-only: a version is never deleted and its
-- name, document and created_at never change, so a stored score always names the rules that
-- produced it. Only active may change, and at most one version is active. document is the rule
-- set's canonical JSON; created_at is UTC Unix seconds.
CREATE TABLE rule_set_version (
    version INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    document TEXT NOT NULL CHECK (json_valid(document)),
    created_at INTEGER NOT NULL,
    active INTEGER NOT NULL DEFAULT 0 CHECK (active IN (0, 1))
) STRICT;

CREATE UNIQUE INDEX rule_set_version_one_active ON rule_set_version (active) WHERE active = 1;

CREATE TRIGGER rule_set_version_no_delete BEFORE DELETE ON rule_set_version
BEGIN
    SELECT RAISE(ABORT, 'rule_set_version is append-only');
END;

CREATE TRIGGER rule_set_version_no_update BEFORE UPDATE ON rule_set_version
WHEN NEW.version IS NOT OLD.version OR NEW.name IS NOT OLD.name OR NEW.document IS NOT OLD.document
    OR NEW.created_at IS NOT OLD.created_at
BEGIN
    SELECT RAISE(ABORT, 'rule_set_version is append-only');
END;

-- A posting's score under one rule-set version. static_points is the sum of the points that don't
-- depend on time (every factor but age). scored_at is UTC Unix seconds, the time the score is as
-- of. explanation is the scorer's result as UTF-8 JSON, {"format": 1, ...}. Scores go with their
-- posting when it's pruned.
CREATE TABLE posting_score (
    posting_id INTEGER NOT NULL REFERENCES posting(id) ON DELETE CASCADE,
    rule_set_version INTEGER NOT NULL REFERENCES rule_set_version(version),
    score REAL NOT NULL CHECK (score BETWEEN 0 AND 100),
    curated INTEGER NOT NULL CHECK (curated IN (0, 1)),
    static_points REAL NOT NULL,
    scored_at INTEGER NOT NULL,
    explanation BLOB NOT NULL,
    PRIMARY KEY (posting_id, rule_set_version)
) STRICT;

-- Listing a version's postings best first.
CREATE INDEX posting_score_version_score ON posting_score (rule_set_version, score);
