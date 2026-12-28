-- Migration 005: devices that may reach the library from elsewhere on the network (sprint 10).
-- A device is paired once and holds a token of its own. Only a SHA-256 of the token is kept:
-- the token is 256 random bits, so the hash cannot be turned back into it, and a copy of the
-- catalog does not let anyone in. A revoked device keeps its row, so its token stays refused
-- and the list of what was once paired is not lost.

CREATE TABLE Devices (
    DeviceId    INTEGER PRIMARY KEY,
    Name        TEXT NOT NULL,
    TokenHash   BLOB NOT NULL UNIQUE,
    PairedUtc   TEXT NOT NULL,
    LastSeenUtc TEXT,
    RevokedUtc  TEXT
);
