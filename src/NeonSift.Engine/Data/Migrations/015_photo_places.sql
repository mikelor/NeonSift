-- Migration 015: where the photos were taken, for the map (v0.3, F2.4, #240).
-- The engine keeps every position in memory and reads them all again after the catalog
-- changes. This index holds what it reads and nothing else, so that reading passes over no
-- photo without a position and never touches the table.
--
-- The files that are shown come first, by AssetId, and then those behind another: a pair has
-- the position of the file that is shown, or else of one behind it. The WHERE must stay word
-- for word what PhotoPlaces says.

CREATE INDEX IX_Assets_Places ON Assets (PairedWith, AssetId, Latitude, Longitude) WHERE Latitude IS NOT NULL AND Longitude IS NOT NULL;
