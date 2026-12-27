-- Migration 002: capture time as the camera recorded it.
-- EXIF stores wall-clock time and, only in some files, the offset from UTC. CapturedAt holds
-- the wall-clock time; CapturedAtOffsetMinutes holds the offset when the file has one (UTC is
-- CapturedAt minus the offset). The zone is never guessed, so the column is no longer "Utc".

ALTER TABLE Assets RENAME COLUMN CapturedAtUtc TO CapturedAt;
ALTER TABLE Assets ADD COLUMN CapturedAtOffsetMinutes INTEGER;
