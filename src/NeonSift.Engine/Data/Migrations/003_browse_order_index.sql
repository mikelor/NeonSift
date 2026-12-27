-- Migration 003: an index in the order the grid pages through the catalog.
-- The browse order is newest first by capture time, falling back to when the file was first
-- seen. Without an index on that expression every page sorted the whole table. The plain
-- capture-time index it replaces was never used by a query.

DROP INDEX IX_Assets_CapturedAt;
CREATE INDEX IX_Assets_Browse ON Assets (COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC);
