-- foreign-keys: off
-- Migration 007: a model is its files, not only its name and version (design 11.7, 11.10).
-- FilesKey is a hash over the files that make the stored vectors. NULL is a model recorded
-- before this migration: it takes the key of the files found at the next start, so nothing
-- is embedded again because of the upgrade.
-- UNIQUE has to change, which SQLite does only by building the table again. Embeddings
-- refers to it by name, so foreign keys are off meanwhile and checked before the commit.

CREATE TABLE ModelsRebuilt (
    ModelId    INTEGER PRIMARY KEY,
    Name       TEXT NOT NULL,
    Version    TEXT NOT NULL,
    Dimensions INTEGER NOT NULL,
    IsActive   INTEGER NOT NULL,
    FilesKey   TEXT,
    UNIQUE (Name, Version, FilesKey)
);
INSERT INTO ModelsRebuilt (ModelId, Name, Version, Dimensions, IsActive)
SELECT ModelId, Name, Version, Dimensions, IsActive FROM Models;
DROP TABLE Models;
ALTER TABLE ModelsRebuilt RENAME TO Models;

-- What each model file hashed to, so hundreds of megabytes are read once and not at every start.
CREATE TABLE ModelFiles (
    Path        TEXT PRIMARY KEY,
    Bytes       INTEGER NOT NULL,
    ModifiedUtc TEXT NOT NULL,
    Sha256      BLOB NOT NULL
) WITHOUT ROWID;
