-- Migration 008: filters on the whole library (v0.2, F2.9).
-- In browse order, with everything a filter asks about, so any mix of filters is one pass
-- over this index and no row of the table is read (AssetStore.ListFiltered). An index for each
-- filter was quicker for that one alone and up to 100 ms slower for several together.
-- IX_Assets_Browse stays for the library with no filter: it is a fifth of the size.
--
-- The CASE is the camera as a person sees it: the model, with the maker in front unless the
-- model already starts with it. It must stay word for word what AssetStore.CameraName says.
-- An expression and not a generated column: SQLite's incremental blob reads, which the search
-- index uses for content hashes, refuse a table that has one.

CREATE INDEX IX_Assets_Filter ON Assets (
    COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC, VolumeId,
    CASE WHEN CameraModel IS NULL THEN CameraMake WHEN CameraMake IS NULL OR lower(substr(CameraModel, 1, length(CameraMake))) = lower(CameraMake) THEN CameraModel ELSE CameraMake || ' ' || CameraModel END,
    MediaType, CapturedAt, RelativePath);
