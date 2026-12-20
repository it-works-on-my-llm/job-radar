-- When a posting was first opened, UTC Unix seconds; null means it's new. A repost sets it back to
-- null, so a posting listed again after a long gap is new again.
ALTER TABLE posting ADD COLUMN viewed_at INTEGER;

-- Whether a knock-out excluded the posting, copied from the explanation's flag when the score is
-- saved, so the views don't parse every explanation. Existing scores are filled from it.
ALTER TABLE posting_score ADD COLUMN excluded INTEGER NOT NULL DEFAULT 0 CHECK (excluded IN (0, 1));
UPDATE posting_score SET excluded = 1
WHERE json_valid(CAST(explanation AS TEXT)) AND json_extract(CAST(explanation AS TEXT), '$.excluded') = 1;
