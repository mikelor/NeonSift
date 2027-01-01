# A map of our own

**Question** (#177, decision 11.12). Can NeonSift for Windows have a map without a web view and
without MAUI, drawn by a control of our own, compiled ahead of time on ARM64, with OpenStreetMap's
pictures fetched online by the engine? And can browsers and the phone use the same engine endpoints?

**Answer.** Yes to all three, as far as tried. The Windows control is about 700 lines with its XAML, needs no package the app does not have,
and holds 56 to 60 frames a second with 100,000 made-up photos. The page for browsers is about 50 lines over Leaflet.

## What was built

| | Stands for | What it does |
|---|---|---|
| `Core` | `NeonSift.Presentation` and the engine | The map's arithmetic (`Viewport`), the grouping (`ClusterIndex`), made-up places |
| `Server` | The engine | The only part that talks to OpenStreetMap: keeps tiles on disk, groups photos. Native AOT |
| `App` | `NeonSift.Windows` | `MapView`, a WinUI 3 control, in a window of its own. Native AOT |
| `Web` | `NeonSift.UI` | The same map with Leaflet 1.9.4 (BSD-2-Clause, 43 KB compressed), from the same two addresses |

## Measured

2027-01-01, Snapdragon X2 Elite, on battery, native builds, 150% display scaling, a 1280 x 840 window, 100,000
**made-up** places. Tiles were made by the server itself, so the figures leave out the network. Ranges are over two runs.

| | |
|---|---|
| Grouping for one view, with its JSON | median 1.0 to 2.9 ms, 95 in 100 within 5.2 ms (proposed target: 50 ms) |
| Launch until the map and its markers are drawn | 0.16 to 0.19 s (earlier builds: about 0.5 s) |
| Frames a second while dragging, slow and quick | 59 to 60; slowest 1% 23 to 34 ms |
| Frames a second while zooming from the world to streets and back | 56 to 58; slowest 1% 30 to 33 ms |
| View with no picture yet: slow drag, quick drag, zooming out | 0.9%, 7%, 10 to 11% |
| Jump to anywhere until every tile is there | median 100 ms, worst 167 ms |
| Private memory after launch, and after all of it | 69 to 73 MB, 150 to 163 MB |
| Processor time in 4 s of standing still | 0 to 16 ms |

The movement was set by code, not by a hand.

## Tried, in the native build

* Arrow keys, `=` and `-`, the zoom buttons, the wheel, dragging with the mouse, and a pinch and a
  swipe made by a tool. A drag may begin on a marker; it moves the map and opens nothing.
* Tab reaches the markers, arrows go from one to the next, Enter opens one. Each is a button with a
  name such as "36,537 photos near 47.61, -122.33" in the accessibility tree.
* The view repeats across the date line, markers too.
* Map turned off, and the engine gone: the markers stay on plain ground with a sentence above, and
  the pictures come back by themselves when the engine does.
* In a browser the page asked nobody but the local server for anything.

## Found on the way

* **A cast of something read back from XAML fails under Native AOT, and nothing warns.** Either
  `(Style)Resources["..."]` or `(TranslateTransform)button.RenderTransform` (they were replaced together)
  threw `InvalidCastException`; the ordinary build was fine. Typed fields and properties avoid it (`MarkerButton`).
  The task's error went unseen at first, and the map simply had no markers: work nobody waits for must report its errors.
* **Markers are the dear part, not tiles.** A button for every group, also those off screen, made 849
  of them and frames of 129 ms. Buttons only for what is in view, at most 16 new ones a frame: 31 to 33 ms.
* **Do not fetch the levels a zoom passes through.** A few zooms and drags asked OpenStreetMap for
  over 100 tiles. The control now waits for the level an animated zoom ends at; a pinch still asks on the way.
* **Gray lines show between tiles** unless they are exactly 256 units at a whole zoom and overlap by one in between.
* **The pictures are soft at 150% scaling**, and at a zoom in between: OpenStreetMap serves 256-pixel tiles only.
  Coming to rest at a whole zoom would help; its effect was not tried.
* **XAML Map Control was left out.** Its author says it does not intend to support Native AOT
  ([issue 147](https://github.com/ClemensFischer/XAML-Map-Control/issues/147)), and it needs a newer WinUI than NeonSift has.

## Photos on the map

Tried next, at the owner's wish, with the 1,279 public photos of the recall set (5.2) at made-up places. The trial's top row switches between them.

| Idea | How it does |
|---|---|
| **A photo is its own marker** | One photo is a 60-unit picture; choosing it opens the photo. A group is one of its pictures with a second sheet behind it and the count |
| **Strip** | A row under the map with the group's photos, the first 500. Choosing one rings its place, choosing it again opens it. Takes any number of photos |
| **Spider web** | Up to 22 photos on threads around the group. Lively, and it keeps the place in sight; for a large group it is a sample, with a last tile "+3.5K" that opens the strip. It hides the map around it, and sits where there are no more zooms to take photos at one spot apart |
| **Strip follows the map** | The row always holds what is in view, a quarter of a second after the map rests |
| **Closer look** | The map zooms to the group |

With photos in place of numbers, one run each, the same machine and movements: 54 to 60 frames a second (numbers: 56 to 60), slowest 1%
21 to 45 ms (20 to 34), launch to whole 0.42 s (0.20), private memory 117 MB after launch and 274 MB after all of it (69 and 148).

* **A group is asked for by its cells, not by a rectangle.** The rectangle around a group reaches into its neighbors': a marker of
  19,556 photos opened 21,870. Asked by cells the numbers agree. So "open these in the grid" needs more than an area in `PhotoFilter`.
* **The cells must divide a tile evenly**, or the copy of the world beside it groups differently.
* A photo marker needs more room than a number, so there are fewer: 3 to a tile's width and not 4.
* Which photo stands for a group is only the first one now. It matters a good deal to how the map looks.
* By keyboard: arrows go around the web, Enter opens a photo, Esc comes back to the same one, Esc again closes the web.

**Chosen** by the owner, 2027-01-01: the strip, and the web for groups small enough to show whole (22). The trial still opens every group the one way its top row says.

**Not built, worth trying:** flipping through a group's photos by moving over its marker; a search that leaves only its photos on the map; a time
slider, or playing a trip along a line; a heat layer for whole-world views; the best photo of a group as its cover; "photos near here".

## OpenStreetMap's server

[Its policy](https://operations.osmfoundation.org/policies/tiles/), read 2027-01-01, and what `TileStore` does about it: credit in
view and linked; a User-Agent of its own; tiles kept as long as the answer says (one said 26 hours) and asked again with
`If-None-Match` (seen to work: "not changed"); at most two requests at once; nothing fetched ahead. About 170 requests were made in the first round, and a few dozen with photos.

* What it learns: the computer's internet address, the app's name, and which tiles, so roughly where the person looks.
  Never a photo, a position or a count. A zoom to one photo does tell it a street. NeonSift should open on the world and not on the photos.
* It may block an app without notice and promises nothing. The address must be changeable without a release; how is not settled.
* The policy was not seen to say anything about an app's own local server fetching for its clients. The owner asked on OpenStreetMap's developer
  Discord, 2027-01-01: fine, as long as the credit shows on the map (#238).
* The spike calls itself `MapTileSpike/0.1`. NeonSift has to name itself.

## Not tried

* A real touch screen, touchpad or hand on the wheel; Narrator; high contrast; x64; other display scalings.
* **The Android app** and its web view. The page was tried in a desktop browser only.
* A real library's positions, and the grouping within a filter or while a scan writes.
* An outline of the world for when there are no pictures: today the ground is plain.

## Decided

The owner accepted this on 2027-01-01 (design document, 11.12). Online tiles from OpenStreetMap, off until the person turns the map on, fetched and kept by the engine; a
control of our own on Windows and Leaflet in `NeonSift.UI`. Principle 1, the README, the user guide, the web
page, About and `REVIEW.md` change with it.

## Run it

```powershell
dotnet publish spikes/Map/Server -c Release -r win-arm64 -o artifacts/map-spike/server
dotnet publish spikes/Map/App -c Release -o artifacts/map-spike/app
artifacts/map-spike/server/MapSpikeServer.exe --tiles osm     # or fake, or off; asks OpenStreetMap at most 300 times (--budget)
artifacts/map-spike/app/MapSpikeApp.exe                       # --measure <file> moves the map by itself
artifacts/map-spike/server/MapSpikeServer.exe --bench         # the grouping alone
```

Or all of it at once, photos included: `spikes/Map/try.ps1`.

For the page, put `Web/index.html` in a folder with Leaflet's `dist` as `leaflet`, and give the folder to the server with `--web`.
