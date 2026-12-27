-- Migration 001: volumes, watched roots and assets.
-- Models and Embeddings arrive with the embedding stage (sprint 6).

CREATE TABLE Volumes (
    VolumeId       TEXT PRIMARY KEY,     -- GUID minted by NeonSift
    VolumeGuidPath TEXT,                 -- \\?\Volume{...}\ when available; per machine
    SerialNumber   INTEGER,              -- file-system serial
    Label          TEXT NOT NULL,
    FileSystem     TEXT,
    TotalSizeBytes INTEGER,              -- with serial and label: the cross-machine match key
    IsRemovable    INTEGER NOT NULL,
    LastMountPath  TEXT,
    LastSeenUtc    TEXT NOT NULL
);

CREATE TABLE Roots (                     -- folders the user asked us to watch
    RootId       INTEGER PRIMARY KEY,
    VolumeId     TEXT NOT NULL REFERENCES Volumes(VolumeId),
    RelativePath TEXT NOT NULL,          -- relative to the volume root; '' is the whole volume
    UNIQUE (VolumeId, RelativePath)
);

CREATE TABLE Assets (
    AssetId         INTEGER PRIMARY KEY,
    VolumeId        TEXT NOT NULL REFERENCES Volumes(VolumeId),
    RelativePath    TEXT NOT NULL,       -- relative to the volume root
    FileSizeBytes   INTEGER NOT NULL,
    FileModifiedUtc TEXT NOT NULL,       -- with size: cheap "unchanged?" check
    ContentHash     BLOB,                -- 16-byte XxHash128; NULL until hashed
    MediaType       TEXT NOT NULL,       -- jpeg, heif, raw:rw2, ...
    PipelineState   INTEGER NOT NULL,    -- 0 discovered, 1 hashed, 2 thumbnailed, 3 embedded, 100 failed
    FailureReason   TEXT,
    CapturedAtUtc   TEXT,
    CameraMake      TEXT,
    CameraModel     TEXT,
    LensModel       TEXT,
    Width           INTEGER,
    Height          INTEGER,
    Orientation     INTEGER,
    Latitude        REAL,
    Longitude       REAL,
    IsMissing       INTEGER NOT NULL DEFAULT 0,  -- volume online but file gone
    FirstSeenUtc    TEXT NOT NULL,
    UNIQUE (VolumeId, RelativePath)
);

CREATE INDEX IX_Assets_CapturedAt ON Assets (CapturedAtUtc DESC);
CREATE INDEX IX_Assets_Hash       ON Assets (ContentHash);
CREATE INDEX IX_Assets_Pipeline   ON Assets (PipelineState) WHERE PipelineState < 3 OR PipelineState = 100;
