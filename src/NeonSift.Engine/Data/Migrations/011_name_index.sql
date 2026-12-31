-- Migration 011: an index of names (v0.2, #164 and #173).
-- A search by words looks at what is in the pictures. A person also types what a photo is
-- called: part of a file's name, a folder, a camera, a lens, a tag, an album. FTS5 with the
-- trigram tokenizer finds a part of a name anywhere in it ("P1000" in "P1000123.RW2"),
-- whatever the case of its letters and with or without their accents, in any script. It
-- needs three characters to look for.
--
-- Triggers keep it in step, so a row written in any way (the scanner, a test, a repair by
-- hand) is indexed, and nothing in the engine has to remember to. A photo's row is written
-- again at every scan; it is indexed again only when a name in it changed.

CREATE VIRTUAL TABLE PhotoNames USING fts5(Path, Camera, Lens, tokenize = 'trigram remove_diacritics 1');

INSERT INTO PhotoNames (rowid, Path, Camera, Lens)
SELECT AssetId, RelativePath, trim(COALESCE(CameraMake, '') || ' ' || COALESCE(CameraModel, '')), LensModel FROM Assets;

CREATE TRIGGER TR_Assets_Names_Insert AFTER INSERT ON Assets
BEGIN
    INSERT INTO PhotoNames (rowid, Path, Camera, Lens)
    VALUES (NEW.AssetId, NEW.RelativePath, trim(COALESCE(NEW.CameraMake, '') || ' ' || COALESCE(NEW.CameraModel, '')), NEW.LensModel);
END;

CREATE TRIGGER TR_Assets_Names_Update AFTER UPDATE OF RelativePath, CameraMake, CameraModel, LensModel ON Assets
WHEN OLD.RelativePath IS NOT NEW.RelativePath OR OLD.CameraMake IS NOT NEW.CameraMake
  OR OLD.CameraModel IS NOT NEW.CameraModel OR OLD.LensModel IS NOT NEW.LensModel
BEGIN
    DELETE FROM PhotoNames WHERE rowid = OLD.AssetId;
    INSERT INTO PhotoNames (rowid, Path, Camera, Lens)
    VALUES (NEW.AssetId, NEW.RelativePath, trim(COALESCE(NEW.CameraMake, '') || ' ' || COALESCE(NEW.CameraModel, '')), NEW.LensModel);
END;

CREATE TRIGGER TR_Assets_Names_Delete AFTER DELETE ON Assets
BEGIN
    DELETE FROM PhotoNames WHERE rowid = OLD.AssetId;
END;

-- The names of tags and albums. One row each: a tag's is twice its id, an album's is twice
-- its id and one, so each is found and removed by its row and the two never meet.
CREATE VIRTUAL TABLE LabelNames USING fts5(Name, tokenize = 'trigram remove_diacritics 1');

INSERT INTO LabelNames (rowid, Name) SELECT TagId * 2, Name FROM Tags;
INSERT INTO LabelNames (rowid, Name) SELECT AlbumId * 2 + 1, Name FROM Albums;

CREATE TRIGGER TR_Tags_Names_Insert AFTER INSERT ON Tags
BEGIN
    INSERT INTO LabelNames (rowid, Name) VALUES (NEW.TagId * 2, NEW.Name);
END;

CREATE TRIGGER TR_Tags_Names_Update AFTER UPDATE OF Name ON Tags
BEGIN
    DELETE FROM LabelNames WHERE rowid = OLD.TagId * 2;
    INSERT INTO LabelNames (rowid, Name) VALUES (NEW.TagId * 2, NEW.Name);
END;

CREATE TRIGGER TR_Tags_Names_Delete AFTER DELETE ON Tags
BEGIN
    DELETE FROM LabelNames WHERE rowid = OLD.TagId * 2;
END;

CREATE TRIGGER TR_Albums_Names_Insert AFTER INSERT ON Albums
BEGIN
    INSERT INTO LabelNames (rowid, Name) VALUES (NEW.AlbumId * 2 + 1, NEW.Name);
END;

CREATE TRIGGER TR_Albums_Names_Update AFTER UPDATE OF Name ON Albums
BEGIN
    DELETE FROM LabelNames WHERE rowid = OLD.AlbumId * 2 + 1;
    INSERT INTO LabelNames (rowid, Name) VALUES (NEW.AlbumId * 2 + 1, NEW.Name);
END;

CREATE TRIGGER TR_Albums_Names_Delete AFTER DELETE ON Albums
BEGIN
    DELETE FROM LabelNames WHERE rowid = OLD.AlbumId * 2 + 1;
END;
