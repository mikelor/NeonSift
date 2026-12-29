-- Migration 006: what a person makes (v0.2, F2.12 to F2.14).
-- Everything before this can be made again from the photos. Albums and tags cannot, so they
-- do not hang on a row of Assets: that row goes when its folder is removed, and its id may
-- then be given to another photo. They hang on a MarkedPhoto, which remembers where the
-- photo was and what it held, and is pointed at the photo again when it comes back
-- (MarkedPhotoStore.Reattach; design 8.5).

CREATE TABLE MarkedPhotos (
    PhotoId      INTEGER PRIMARY KEY,
    AssetId      INTEGER UNIQUE REFERENCES Assets(AssetId) ON DELETE SET NULL,  -- NULL: not in the catalog now
    VolumeId     TEXT NOT NULL REFERENCES Volumes(VolumeId),  -- last known place
    RelativePath TEXT NOT NULL,
    ContentHash  BLOB                                         -- last known content; NULL: never hashed
);
CREATE INDEX IX_MarkedPhotos_Detached ON MarkedPhotos (PhotoId) WHERE AssetId IS NULL;

-- A trigger, so no code that moves or re-hashes an asset has to remember to say so. A changed
-- file has no hash until it is read again; until then the last one is kept.
CREATE TRIGGER TR_Assets_MarkedPhotos AFTER UPDATE OF VolumeId, RelativePath, ContentHash ON Assets
BEGIN
    UPDATE MarkedPhotos
    SET VolumeId = NEW.VolumeId, RelativePath = NEW.RelativePath, ContentHash = COALESCE(NEW.ContentHash, ContentHash)
    WHERE AssetId = NEW.AssetId;
END;

CREATE TABLE Albums (
    AlbumId    INTEGER PRIMARY KEY,
    Name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
    CreatedUtc TEXT NOT NULL
);

CREATE TABLE AlbumPhotos (
    AlbumId  INTEGER NOT NULL REFERENCES Albums(AlbumId) ON DELETE CASCADE,
    PhotoId  INTEGER NOT NULL REFERENCES MarkedPhotos(PhotoId) ON DELETE CASCADE,
    AddedUtc TEXT NOT NULL,
    PRIMARY KEY (AlbumId, PhotoId)
) WITHOUT ROWID;
CREATE INDEX IX_AlbumPhotos_Photo ON AlbumPhotos (PhotoId);

CREATE TABLE Tags (
    TagId INTEGER PRIMARY KEY,
    Name  TEXT NOT NULL UNIQUE COLLATE NOCASE
);

CREATE TABLE PhotoTags (
    TagId   INTEGER NOT NULL REFERENCES Tags(TagId) ON DELETE CASCADE,
    PhotoId INTEGER NOT NULL REFERENCES MarkedPhotos(PhotoId) ON DELETE CASCADE,
    PRIMARY KEY (TagId, PhotoId)
) WITHOUT ROWID;
CREATE INDEX IX_PhotoTags_Photo ON PhotoTags (PhotoId);
