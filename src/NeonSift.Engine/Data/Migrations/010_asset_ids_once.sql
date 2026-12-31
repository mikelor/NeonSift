-- Migration 010: a photo's id is never given to another photo (v0.2, #170).
-- SQLite gives a new row the highest id there is plus one, so when the newest photos go (their
-- folder is removed) the next photos found get their ids. Until albums that did no harm: an id
-- was only ever used at once. Now a person selects photos and then says "put these in an
-- album", by id; between the two the folder may go and another photo take an id, and the
-- album would get a photo nobody chose. So the highest id ever given is remembered here, and
-- AssetStore.Upsert gives the one after it. Assets is not rebuilt with AUTOINCREMENT: that
-- would copy the largest table and everything that refers to it.

CREATE TABLE AssetIdMark (
    One     INTEGER PRIMARY KEY CHECK (One = 1),   -- one row
    Highest INTEGER NOT NULL
);
INSERT INTO AssetIdMark (One, Highest) SELECT 1, COALESCE(MAX(AssetId), 0) FROM Assets;

-- The photos whose file is gone, which are few: an album leaves them out of its count and its
-- list (AlbumStore.Present), and with this it does so without reading the row of every photo
-- it holds. The WHERE must stay word for word what AlbumStore says, or SQLite does not use it.
CREATE INDEX IX_Assets_Missing ON Assets (AssetId) WHERE IsMissing = 1;

-- A trigger, so a row put in any other way (a test, a repair by hand) is counted too.
CREATE TRIGGER TR_Assets_IdMark AFTER INSERT ON Assets
BEGIN
    UPDATE AssetIdMark SET Highest = NEW.AssetId WHERE Highest < NEW.AssetId;
END;
