-- Migration 012: a tag's id is never given to another tag (v0.2, #172).
-- SQLite gives a new row the highest id there is plus one, and a tag goes when it is taken
-- off its last photo, so the next tag made got the id of the newest one that went. A filter
-- left on, or an address kept on a phone, still names that id, and would then show another
-- tag's photos. As for photos (010), the highest id ever given is remembered here, and
-- TagStore.Add gives the one after it.

CREATE TABLE TagIdMark (
    One     INTEGER PRIMARY KEY CHECK (One = 1),   -- one row
    Highest INTEGER NOT NULL
);
INSERT INTO TagIdMark (One, Highest) SELECT 1, COALESCE(MAX(TagId), 0) FROM Tags;

-- A trigger, so a row put in any other way (a test, a repair by hand) is counted too.
CREATE TRIGGER TR_Tags_IdMark AFTER INSERT ON Tags
BEGIN
    UPDATE TagIdMark SET Highest = NEW.TagId WHERE Highest < NEW.TagId;
END;
