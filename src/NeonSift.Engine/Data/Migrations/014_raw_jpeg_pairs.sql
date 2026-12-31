-- Migration 014: a RAW and the JPEG beside it are one photo (v0.2, F2.2, #175).
-- A RAW file that has a JPEG or HEIF of the same name in the same folder is kept behind it:
-- PairedWith names the file that is shown. Every list of photos, and every count of them,
-- is of the rows where it is NULL. Which rows those are is worked out by PairStore.Refresh,
-- in code, after each scan and once when the engine starts: nothing is paired here, so an
-- existing catalog has its pairs a moment after it is first opened by this version.
--
-- When the shown file's row goes, the RAW is a photo of its own again.

ALTER TABLE Assets ADD COLUMN PairedWith INTEGER REFERENCES Assets(AssetId) ON DELETE SET NULL;

-- The files behind another, by the file they are behind: which files a photo has, which
-- kinds of RAW there are for the filter, and what a row's deletion has to set free. The
-- WHERE must stay word for word what PairStore says, or SQLite does not use it.
CREATE INDEX IX_Assets_Behind ON Assets (PairedWith, MediaType) WHERE PairedWith IS NOT NULL;

-- The two indexes the grid is read from now hold only the photos that are shown, so a page,
-- a count and a filter pass over no file that is behind another. As 003 and 008 made them,
-- with the WHERE; it must stay word for word what AssetStore says.
DROP INDEX IX_Assets_Browse;
CREATE INDEX IX_Assets_Browse ON Assets (COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC) WHERE PairedWith IS NULL;

DROP INDEX IX_Assets_Filter;
CREATE INDEX IX_Assets_Filter ON Assets (
    COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC, VolumeId,
    CASE WHEN CameraModel IS NULL THEN CameraMake WHEN CameraMake IS NULL OR lower(substr(CameraModel, 1, length(CameraMake))) = lower(CameraMake) THEN CameraModel ELSE CameraMake || ' ' || CameraModel END,
    MediaType, CapturedAt, RelativePath) WHERE PairedWith IS NULL;
