-- Migration 004: where embeddings live (sprint 6).
-- An embedding belongs to content, not to a file: duplicates and moved files share one, and
-- it is keyed by model so a new model can be indexed while the old vectors are still there.
-- The vector is Dimensions x 16-bit floats, little-endian, L2-normalized.

CREATE TABLE Models (
    ModelId    INTEGER PRIMARY KEY,
    Name       TEXT NOT NULL,
    Version    TEXT NOT NULL,
    Dimensions INTEGER NOT NULL,
    IsActive   INTEGER NOT NULL,
    UNIQUE (Name, Version)
);

CREATE TABLE Embeddings (
    ContentHash BLOB NOT NULL,
    ModelId     INTEGER NOT NULL REFERENCES Models(ModelId),
    Vector      BLOB NOT NULL,
    PRIMARY KEY (ContentHash, ModelId)
) WITHOUT ROWID;
