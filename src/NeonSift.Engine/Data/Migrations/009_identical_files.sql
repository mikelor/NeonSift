-- Migration 009: groups of identical files (v0.2, F2.11).
-- Every file that can be one of a group, by its contents and then its size, so that finding
-- the groups is one pass over this index, in the order they are grouped by
-- (AssetStore.CountDuplicates, ListDuplicates). Without it the same took about half a second
-- at 100,000 photos. The WHERE must stay word for word what AssetStore.CanBeCopy says, or
-- SQLite does not use the index.

CREATE INDEX IX_Assets_Copies ON Assets (ContentHash, FileSizeBytes)
    WHERE IsMissing = 0 AND ContentHash IS NOT NULL AND FileSizeBytes > 0;
