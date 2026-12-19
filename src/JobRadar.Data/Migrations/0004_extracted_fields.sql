-- Extracted fields, written at ingest. Every column is null until a posting is extracted.
-- title_clean is the title to show; title_key and title_family_key group like titles.
-- seniority is one of the 12 level names, and seniority_confidence is 0 high, 1 medium, 2 low.
-- locations is a JSON array of place strings. workplace: 0 unknown, 1 remote, 2 hybrid, 3 onsite.
-- employment_type: 0 unknown, 1 fullTime, 2 partTime, 3 contract, 4 temporary, 5 internship.
-- Salary amounts are whole minor units of salary_currency (an ISO 4217 code), and salary_period
-- is 0 unknown, 1 year, 2 month, 3 week, 4 day, 5 hour. posted_at and effective_at are UTC Unix
-- seconds. evidence is the extractor's encoded provenance. config_version and extractor_version
-- name what produced the fields, and fields_hash (16 bytes of SHA-256 of their canonical
-- encoding) lets ingest skip rewriting fields that haven't changed.
ALTER TABLE posting ADD COLUMN title_clean TEXT;
ALTER TABLE posting ADD COLUMN title_key TEXT;
ALTER TABLE posting ADD COLUMN title_family_key TEXT;
ALTER TABLE posting ADD COLUMN seniority TEXT CHECK (seniority IN (
    'intern', 'junior', 'mid', 'senior', 'staff', 'principal', 'lead', 'manager', 'head', 'director', 'vp', 'clevel'));
ALTER TABLE posting ADD COLUMN seniority_confidence INTEGER CHECK (seniority_confidence BETWEEN 0 AND 2);
ALTER TABLE posting ADD COLUMN company TEXT;
ALTER TABLE posting ADD COLUMN department TEXT;
ALTER TABLE posting ADD COLUMN locations TEXT CHECK (json_valid(locations));
ALTER TABLE posting ADD COLUMN workplace INTEGER CHECK (workplace BETWEEN 0 AND 3);
ALTER TABLE posting ADD COLUMN employment_type INTEGER CHECK (employment_type BETWEEN 0 AND 5);
ALTER TABLE posting ADD COLUMN salary_min_minor INTEGER;
ALTER TABLE posting ADD COLUMN salary_max_minor INTEGER;
ALTER TABLE posting ADD COLUMN salary_currency TEXT CHECK (length(salary_currency) = 3);
ALTER TABLE posting ADD COLUMN salary_period INTEGER CHECK (salary_period BETWEEN 0 AND 5);
ALTER TABLE posting ADD COLUMN posted_at INTEGER;
ALTER TABLE posting ADD COLUMN effective_at INTEGER;
ALTER TABLE posting ADD COLUMN evidence BLOB;
ALTER TABLE posting ADD COLUMN config_version TEXT;
ALTER TABLE posting ADD COLUMN extractor_version INTEGER;
ALTER TABLE posting ADD COLUMN fields_hash BLOB CHECK (length(fields_hash) = 16);

-- The exact UTC Unix second a seen key was first seen. Null for keys first seen before this
-- migration, which keep only first_seen_day.
ALTER TABLE seen ADD COLUMN first_seen_at INTEGER;

-- Pruning finds descriptions no posting uses any more; freshness sorts by effective date.
CREATE INDEX posting_description_hash ON posting (description_hash);
CREATE INDEX posting_effective_at ON posting (effective_at);
