-- Migration 013: an album's id is never given to another album (v0.2, #170).
-- As for tags (012) and photos (010). SQLite gives a new row the highest id there is plus
-- one, so an album made after the newest one was deleted got its id. An address kept on a
-- phone, or a page still open there, names the album by that id and would then show the
-- new album. The highest id ever given is remembered here, and AlbumStore.Create gives the
-- one after it.

CREATE TABLE AlbumIdMark (
    One     INTEGER PRIMARY KEY CHECK (One = 1),   -- one row
    Highest INTEGER NOT NULL
);
INSERT INTO AlbumIdMark (One, Highest) SELECT 1, COALESCE(MAX(AlbumId), 0) FROM Albums;

-- A trigger, so a row put in any other way (a test, a repair by hand) is counted too.
CREATE TRIGGER TR_Albums_IdMark AFTER INSERT ON Albums
BEGIN
    UPDATE AlbumIdMark SET Highest = NEW.AlbumId WHERE Highest < NEW.AlbumId;
END;
