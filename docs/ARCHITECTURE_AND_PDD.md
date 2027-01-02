# NeonSift — Product Design Document & MVP Architecture

| | |
|---|---|
| **Status** | v0.1 released 2026-12-29. Section 5.3 is the plan for what follows, and says what of it is built |
| **Primary target** | Windows 11 on ARM64 (Snapdragon X Elite / X2 Elite) |
| **Also builds on** | Windows x64 (CPU inference backend) so anyone can develop and CI can run |
| **Stack** | .NET 11, C# 15, Aspire (dev orchestration), .NET MAUI Blazor Hybrid, Blazor Web; WinUI 3 for Windows in v0.2 (11.14) |
| **Clients** | Windows desktop (MAUI in v0.1, WinUI 3 from v0.2), Android / iOS (MAUI), any LAN browser (Blazor Web) |

> **Reading guide.** Part I is the product view, Part II the architecture. Section 12 lists
> what changed from the v1.0 draft and why. Section 11 lists the decisions, the few still
> open, and what is knowingly carried past v0.1. The spikes of sprint 2 are all recorded
> where they applied; nothing is marked as an unproven assumption any more.

---

## PART I — PRODUCT

### 1. Vision

**NeonSift** is an open-source, local-first photo library and semantic search engine. You point
it at folders, external SSDs and camera cards; it catalogs everything, and you find photos by
describing them (*"red kayak at sunset on an alpine lake"*) or by example ("more like this").
Nothing leaves the machine.

It is built first for Snapdragon PCs, where the NPU makes embedding a large library cheap in
both time and battery. The inference layer is pluggable so that other accelerators (NVIDIA,
Intel, AMD) can be added later without touching the rest of the system.

### 2. Principles

1. **Local-first and private.** No cloud dependency, no telemetry leaving the device. From
   v0.3 there is one exception, off until the person turns it on: the map's pictures come from
   OpenStreetMap's server, or one the person chose, which then sees which parts of the world are
   looked at (11.12).
2. **Non-destructive.** NeonSift never modifies originals. Writes go to its own database, its
   thumbnail cache, and (post-MVP, opt-in) XMP sidecars. Planned for v0.4, one more: photos
   copied from a paired phone are written as new files into the folder the person set for that
   phone, where nothing that is there is replaced, changed or deleted (11.15).
3. **Useful without AI.** Cataloging, thumbnails, browse and metadata filters must work even
   if no accelerator is present or the model has not finished indexing.
4. **Hardware-aware, not hardware-locked.** Use the NPU when it is there; degrade to CPU
   gracefully; never refuse to run.
5. **Measured, not assumed.** Every performance number in this document is a target until a
   benchmark in the repo confirms it.

### 3. Personas

1. **High-volume enthusiast / travel photographer.** Thousands of RAW+JPEG frames per trip
   (`.RW2`, `.ARW`, `.CR3`, `.DNG`) spread across internal NVMe, USB4 SSDs and SD cards. Wants
   instant natural-language recall without cloud fees.
2. **Offline archivist.** 100k–500k+ assets on detachable volumes. Needs to search and browse
   thumbnails for drives that are not plugged in, and be told *which* drive holds the original.
3. **Multi-screen browser.** Works at the desktop app, then picks up a phone or tablet on the
   same network and browses the same library.

### 4. Hardware envelope

| Tier | Example | Inference path | Status |
|---|---|---|---|
| Primary | Snapdragon X2 Elite, X Elite, X Plus | Hexagon NPU via ONNX Runtime QNN EP | MVP |
| Baseline | Any Windows 11 ARM64 or x64 PC | ONNX Runtime CPU EP | MVP (dev, CI, fallback) |
| vNext | NVIDIA RTX | TensorRT-RTX EP | Post-MVP |
| vNext | Intel / AMD NPU and GPU | OpenVINO / VitisAI / DirectML EPs | Post-MVP |
| vNext | Snapdragon Android phones | QNN EP on-device | Post-MVP (F2.7) |

What the design actually leans on:

* **NPU** for sustained, low-power image embedding during bulk ingestion.
* **CPU SIMD (ARM64 NEON / x64 AVX2)** for brute-force vector search. No ANN index is needed
  at this scale.
* **Fast unified memory** so the whole vector index lives in RAM (about 307 MB per 100k photos
  at FP32, see 8.3).
* **Fast I/O** (USB4, PCIe, SD Express) — ingestion is usually I/O-bound, not inference-bound.

Vendor spec-sheet numbers (TOPS, GHz, GB/s) are deliberately left out; they are not inputs to
any design decision here and they go stale.

### 5. Requirements

#### 5.1 MVP (v0.1 "Sift Core")

| ID | Feature | Acceptance |
|---|---|---|
| F1.1 | **Volume-aware catalog** | Add folders on fixed or removable volumes. Assets stay browsable and searchable when the volume is offline, flagged as such. Survives drive-letter changes. |
| F1.2 | **Incremental scan** | Rescan skips unchanged files using size + mtime; content hash (`XxHash128`) detects moves, renames and exact duplicates without re-embedding. |
| F1.3 | **Metadata** | EXIF capture time, camera, lens, dimensions, orientation, GPS. |
| F1.4 | **Thumbnails** | JPEG/PNG/TIFF decode; HEIF/AVIF where the OS codec is installed; RAW via the embedded JPEG preview. Cached locally, keyed by content hash. |
| F1.5 | **Embedding** | CLIP-family image and text encoders run on the NPU when available, CPU otherwise. Background queue that pauses on battery saver / thermal pressure. Resumable. |
| F1.6 | **Semantic search** | Text-to-image and image-to-image ("find similar") over the full library, combinable with volume and date filters. |
| F1.7 | **Shared UI** | One Razor component library: virtualized grid, search bar, filters, detail/EXIF inspector, ingestion status. Runs in the Windows MAUI app and in a browser. |
| F1.8 | **Mobile companion** | MAUI Android app that pairs with the desktop engine over LAN and offers the same browse/search UI. iOS follows after v0.1. |
| F1.9 | **Aspire dev loop** | `aspire run` starts engine + web with dashboard, logs, traces and metrics. |

**Non-goals for MVP:** editing, cloud sync, multi-user accounts, face recognition, video,
full-resolution RAW development, writing to originals or sidecars.

#### 5.2 Performance targets (verified in sprint 12 on a 100,000-photo library)

| Metric | Target | Where it stands |
|---|---|---|
| Vector scan, 100k assets | p95 < 10 ms | **Met.** Engine-side, excludes text encoding. Sprint 7, X2 Elite, 12 cores: 2.9 ms mean for 100,000 vectors of 768-d (10.3 ms on one core); see 8.3 |
| End-to-end text search | p95 < 100 ms | **Met.** Includes the text encoder. Sprint 12, 100,000 photos, NPU, over HTTP on the same machine: p95 7.7 ms for 60 different queries, 4.7 ms repeated. The first search after a start is separate: about 1.2 s while the index and the encoders load, see cold start |
| Embedding throughput on NPU | 100 photos/s or more on the X2 Elite on mains, with thumbnails already made (was "measure first") | **Met: 168 photos/s** over the 100,000-photo library once thumbnails were done, 78 photos/s while the thumbnail stage was still running beside it (sprint 12). On battery it is slowed on purpose (8.1) and has no target. Sprint 8, X2 Elite, native build, mains power: 89 photos/s end to end on 360 synthetic photos (4.0 s against 25.0 s on the CPU), 3.8 ms in the image encoder per photo. Reading and resizing the picture is now the larger part. The measurements are in 8.2. The X Elite was not measured: the project has no such machine (carried past v0.1, 11) |
| Embedding throughput on CPU | 10 photos/s or more on the X2 Elite (was "measure first") | **Met on 360 photos, not run over the whole library:** at 14 photos/s the 100,000 would take two hours, which a v0.1 check did not need. Sprint 6: about 14 photos/s end to end on the X2 Elite, 67 ms in the image encoder per photo. The measurements are listed under this table |
| Scan and hash (before thumbnails) | 1,000 files/s or more from an internal SSD, files in the OS cache; a rescan with nothing changed under 1 s per 100,000 files (was "measure first") | **Met.** Sprint 12: the rescan of 100,000 unchanged files at start-up takes 0.4 s. Sprint 3, X2 Elite, internal SSD, native build, 20,000 files / 1.1 GB: about 5,000 files/s once the files are in the OS cache (3.9 s); 42 s the first time the freshly written files were read. Rescan with nothing changed: 0.1 s. Hashing alone: 32 MB in 3.9 ms warm |
| Thumbnail stage (metadata + grid and preview thumbnails) | 50 photos/s or more for 12 MP JPEGs on the X2 Elite's internal SSD; over a network the link sets the pace (was "measure first") | **Met on synthetic photos.** Sprint 12: 100,000 synthetic 1.2 MP photos scanned, hashed and thumbnailed in 366 s (273 photos/s) while embedding ran beside it. Sprint 4, X2 Elite (12 cores, 6 workers), internal SSD, native build, **synthetic** 12 MP JPEGs of 5 MB each, 2,000 files / 9.6 GB, scan + hash + thumbnails: 26 s with the files in the OS cache (76 photos/s); 77 s the first time the freshly written files were read (26 photos/s). Peak working set 239 MB. One photo on one core (`ThumbnailBenchmarks`): 57 ms at 12 MP (decode 49 ms, both encodes 7 ms), 102 ms at 24 MP. **Real photos over a network share** (Wi-Fi, a plain file read from the share runs at 33 MB/s): 1,947 files / 19.3 GB (1,452 JPEG at 20 MP, 431 Panasonic RW2, 64 PNG) in 10 min 14 s, which is 31 MB/s, so the link set the pace, not the decode; 1,094 files / 1.2 GB (9 MP phone JPEGs and one HEIC) in 53 s (21 photos/s). No failures in either. Real photos on a local disk were not measured: the owner's real library is on a network share, and v0.1 does not wait for it (carried past v0.1 in 11) |
| A view of the map, 100,000 photos (v0.3, #248) | Groups in under 50 ms, with each kind of filter and while a scan writes | **Met while the map is dragged or zoomed, not for every filter on the first view after a change.** X2 Elite **on battery**, a made-up catalog: dragged 0.2 ms or less, another zoom under 5 ms at the zooms of a country, 22 to 35 ms at a street's. The list of the strip that follows the map: 0.6 to 2.3 ms after a drag (slowest 3.7), 32 to 57 after a change. The first view after the catalog changed, and any view while a scan writes, 34 to 65 ms by the filter (median; slowest 129), and 40 to 81 in a second run. What goes past 50 is one pass over the filters' index, the one a filtered page of the grid takes too (8.5). 8.5 has the table. **On mains met with every filter** (#265): 28 to 44 ms, slowest 48; see "v0.3 on the same library" below |
| Engine cold start | **Re-set in sprint 12:** answering (browse) within 1.5 s and the first search answered within 3 s at 100k assets. Was: "ready to search" in < 1 s | **Met as re-set:** 1.1 s to the first answer and the first page of photos, 2.3 s to the first search answered (0.55 s to the first answer on an empty catalog). The old target counted only the index, which alone takes 0.95 s for 100,000 vectors; a start also checks photos against their embeddings (0.3 s) and loads both NPU encoders when the first search arrives (0.5 s, left until then so that a session that only browses stays at a few hundred MB). Sprint 12 found that check taking 5.4 s and brought the start down from 6.1 s; the details are under this table. The first launch after the machine restarts was not measured. **v0.2, on battery, does not meet it:** on the NPU 1.7 to 2.0 s and 4.3 to 4.8 s, both over; on the CPU 0.9 to 1.1 s, which meets it, and 2.9 to 3.5 s, which is over at its upper end. See "v0.2 on the same library" below. **v0.3, on mains:** the first answer is met on both, 1.2 s and 0.75 s; the first search is met on the CPU, 2.4 s, and missed on the NPU by up to 0.2 s, as v0.2 misses it on the same day. **v0.3.1, on mains, meets it on both:** on the NPU 0.1 s and 2.4 to 2.5 s, on the CPU 0.75 s and 2.3 s; see "v0.3.1 on the same library" |
| Grid scroll | **Re-set in sprint 12:** a page of 100 photos from the engine in under 10 ms anywhere in a 100k catalog, and a jump anywhere in the grid shows pictures within 0.2 s. Was: 60 fps | **Met as re-set, and since v0.3.1 with room to spare:** 0.5 to 1.1 ms (median), 95 in 100 within 1.3 ms, anywhere in the 100,000-photo library (#286). Before that: sprint 12, 100,000 different photos: a page of 100 takes 2.6 to 2.9 ms (median; p95 3.5 to 4.4 ms) at the start, the middle and the end. **With RAW+JPEG pairs (v0.2, #175) the end of the catalog is at the target, not under it:** read straight from the catalog with the count, on a made-up catalog, a page takes 4.8, 6.8 and 8.9 ms at the start, middle and end of 100,000 photos without pairs, and 5.8, 8.5 and 10.9 ms when half of them have a RAW behind them (150,117 files); see 8.5. That figure includes the count and is not the sprint 12 one, so the two are not to be compared; what it shows is 1 to 2 ms more for the larger table, and that the last page of a library of pairs could pass 10 ms. **Since v0.3.1 it is 0.2 ms, and the slowest place, the middle, 3.1 ms** (the same benchmark). A frame rate was never measured and is no longer the target: nothing in the project can read one from the app's web view without a person and a profiler, and what the engine controls is how fast a page arrives. Carried past v0.1 as a measurement (11). Virtualized; thumbnails lazy-loaded. Sprint 5, X2 Elite, native engine, a **synthetic** catalog of 100,000 rows (360 generated pictures repeated, so thumbnails soon come from the browser's cache): a page of 100 photos takes 2.3 ms at the start, 2.7 ms in the middle and 4.8 ms at the end (median of 40, engine alone); a jump to the middle or the end of the grid shows a full screen of pictures in about 0.1 s; the page holds about 210 elements wherever it is scrolled to. Engine working set 59 MB, web host 130 MB. |

Sprint 12, the whole pipeline on 100,000 photos. X2 Elite (12 cores, 64 GB), native
engine, NPU (`qnn-htp`), mains power; the library on one internal SSD and the engine's data
on another. The photos are **synthetic** (`make-library` in `NeonSift.Benchmarks`: 1280 × 960
generated landscapes of about 52 KB with dates and cameras, 2% PNG screenshots, and per
thousand one exact copy, one JPEG cut short and one empty file), so decode times are
far below a camera's files; the counts, the catalog, the index and search are real.

* **Making the library:** `dotnet run -c Release --project tests/NeonSift.Benchmarks -- make-library <folder>`
  wrote 100,000 files, 5.2 GB, in 161 s. The same seed gives the same files.
* **Ingestion from an empty catalog:** 13 min 9 s to everything searchable. 100,000 found,
  99,900 browsable and searchable, 100 failed with their reasons (the empty files), which is
  what the library plants. Scan, hash and thumbnails were done after 366 s.
* **Disk:** 7.5 GB of engine data for 5.2 GB of photos: catalog 489 MB, thumbnails 6.3 GB,
  compiled NPU models 722 MB. With camera-sized originals the thumbnails stay about this
  size and the originals grow, so plan for roughly 7 GB per 100,000 photos.
* **Memory:** engine working set 1.6 to 1.9 GB while ingesting (peak 3.5 GB), 1.2 GB
  (480 MB private) after a restart and a search, with both NPU encoders and the index
  loaded. The Windows app and the phone were not measured against this library.
* **Search over HTTP:** 60 different text queries p50 6.3 ms, p95 7.7 ms, slowest 8.2 ms;
  the same again from the cache p50 4.1 ms, p95 4.7 ms; with a date range p95 4.7 ms;
  by a photo p95 4.4 ms.
* **Cold start:** the engine answered its first request after 6.1 s. All but a second of
  that was one statement in the start-up check (`EmbeddingStore.Reconcile`), which asked
  for every photo in turn whether an embedding exists and walked the embeddings, vectors
  and all, each time: 5.4 s. Asked once as "content that has an embedding" it takes
  0.14 s, and the start is 1.04 to 1.13 s to the first answer, 2.25 to 2.45 s to the first
  search answered, 8 to 22 ms for the second.
* **Not measured, and carried past v0.1 (11):** frame rate while scrolling; the CPU
  backend over the whole library; ingestion on battery; the phone over Wi-Fi against this
  library; a stop and restart in the middle of an ingestion at this size; real photos on a
  local disk; the first launch after the machine restarts.
* **What needs the reference machine:** every number above. `NeonSift.Benchmarks` repeats
  the parts that need no library (vector scan, hashing, thumbnails, preprocessing) on any
  machine; the NPU numbers need a Snapdragon PC and the model.

v0.2 on the same library, measured 2026-12-31 (#180). The same X2 Elite, the native engine
of 0.2.0, **on battery** (Windows' Balanced plan), with a browser open on the same machine:
runs taken while something else was busy came out up to three times slower and are left
out. The engine's data is a copy of the sprint 12 folder, so the catalog is the one v0.1
wrote, and so are the models compiled for the NPU. Everything was measured twice: with the
model on the CPU, which is what a computer has until the person at it accepts Qualcomm's
license, and on the NPU, with that acceptance copied into the folder. Times are as a
client sees them over HTTP on the same machine, one connection kept open.

* **The upgrade.** The first start of 0.2.0 on the v0.1 catalog of 100,000 photos answered
  after 7.3 s: nine migrations (schema 5 to 14), among them the index of names and the
  search for RAW+JPEG pairs. Afterwards 100,000 photos, 99,900 browsable and 99,900
  searchable, as before: nothing was made searchable again.
* **Cold start after that, CPU:** 0.88 to 1.08 s to the first answer and 0.90 to 1.09 s to
  the first page of photos. A search sent at once is answered 2.9 to 3.5 s after the
  start, **which at its upper end is over the 3 s target too**: the CPU takes longer than
  the NPU to load the text encoder, and it is what an Intel or AMD PC always uses, and a
  Snapdragon PC until the NPU is set up.
* **Cold start after that, NPU:** 1.74 to 1.96 s to the first answer and the first page
  (v0.1: 1.04 to 1.13 s), and a search sent at once is answered 4.3 to 4.8 s after the
  start (v0.1: 2.25 to 2.45 s). **Both miss the targets of the table above (1.5 s and
  3 s), which v0.1 met on the NPU.** Two things are behind it. The engine asks Windows ML for
  Qualcomm's software and registers it before it answers anything, which is the 0.85 s
  between the two backends; and the search index takes 1.7 s to load at a start (0.95 s
  in v0.1) while the start-up scan of the 100,000 files reads the same catalog. A search
  sent six seconds after the start, when both are done, takes 1.1 to 1.5 s, which is the
  two encoders loading. Neither is changed for v0.2: the app shows photos within two
  seconds and the first search is the only slow one (the second takes 9 to 15 ms).
  Registering the NPU's software after the engine has begun to answer is the way to get
  the first second back.
* **The index load was worse, and that part is fixed.** These runs first showed it taking
  2.0 to 2.4 s, and the first search 4 s on either backend. The statement that reads the
  rows gained `PairedWith IS NULL` with RAW+JPEG pairs, and with it SQLite chose to walk
  the index on `ContentHash` and fetch every row out of order: 0.46 to 0.52 s for the
  100,000 rows against 0.10 s read in the table's own order. It now says `NOT INDEXED`.
* **A page of 100 photos, no filter:** median 4.8, 5.4 and 8.4 ms at the start, the middle
  and the end; 95 in 100 within 6.8, 7.5 and 10.6 ms (v0.1: median 2.6 to 2.9 ms, 95 in 100
  within 3.5 to 4.4 ms). **Worse than v0.1 by 2 to 6 ms, and the last page is at the 10 ms
  target, not under it.** The page now carries the count of photos and leaves out the RAW
  behind a pair, and the catalog is larger (8.5 has the same figures read straight from
  the catalog). It is not changed for v0.2: a page still arrives well inside a frame or
  two, and the one way to make it a lookup, the kept list that filters use, costs a walk
  of the library after every write, which is when a first scan is showing its photos.
  (These are the CPU runs; the two NPU runs gave medians of 4.5, 5.5 and 8.2 ms and 95 in
  100 within 5.8, 10.5 and 13.1 ms at worst, on a machine that was also doing other work.)
* **A page of 100 with a filter** (one camera of 19,589 photos, at its start, middle and
  end; one year of days; PNG only): median 0.6 to 0.8 ms, 95 in 100 within 1.1 ms, once
  the filter's list is kept (8.5 has the first page after a change: 12 to 28 ms).
* **Search by description, NPU:** 60 different descriptions, median 8.0 ms and 95 in 100
  within 10.9 ms, of which the engine counts 7.1 and 8.5 (v0.1: 6.3 and 7.7 ms as the
  client saw them); the same 60 again, from the cache, median 4.9 ms and 95 in 100 within
  7.6 ms (v0.1: 4.1 and 4.7 ms). With a date range, from the cache: median 2.2 ms, 95 in
  100 within 2.6 ms. By a photo: median 4.8 ms, 95 in 100 within 6.3 ms. That was with the
  compiled models v0.1 left, as an upgraded computer has them. With them deleted, the NPU
  compiled both again in about 10 s at the first search, and the same run gave 7.4 and
  8.9 ms, 4.9 and 5.7 ms from the cache: the same within what this machine varies by.
  ONNX Runtime calls the compiled models "supported but suboptimal" either way, fresh or
  old, so that warning is not about the upgrade.
* **Search by description, CPU:** 60 different descriptions, median 31.6 ms and 95 in 100
  within 36.6 ms, of which the engine counts 30.5 and 35.2; the same 60 again, from the
  cache, median 5.5 ms and 95 in 100 within 6.5 ms (v0.1 on the NPU: 4.1 and 4.7 ms). With
  a date range, from the cache: median 1.7 ms, 95 in 100 within 2.6 ms. By a photo: median
  5.1 ms, 95 in 100 within 5.5 ms (v0.1: 95 in 100 within 4.4 ms). A search now also asks
  the index of names, which is the millisecond or so more.
* **Search by name** (the whole search, words already in the cache): a file's name
  ("IMG_004242", one photo by name) median 14.6 ms, 95 in 100 within 17.1 ms; a word in
  thousands of names ("2018", "screenshot", "2019-06"; 60 of the 120 answered are by name)
  median 8.2 to 9.4 ms, 95 in 100 within 11.7 ms; words in no name, 4.0 to 4.7 ms.
* **Finding album photos again** (`MarkedPhotoStore.Reattach`, `measure-reattach`, a
  made-up catalog of 100,000 photos with 20,000 in one album): 97 ms after a scan that
  lost nothing; 1.0 s when their folder was removed and added again; 1.3 s when the same
  files turned up in another folder; 1.2 s when they are gone and stay gone, which is paid
  after every scan until they return. **This last case was found to be far slower and was
  fixed** before these figures: it took 210 s for 4,000 lost photos in a catalog of
  20,000, with the catalog's only writer held, because one of its three questions asked
  for every lost photo whether anything on its drive still waited to be hashed, and
  walked the drive's rows each time (89 ms a photo at 100,000). It is now asked once.
* **Not measured for v0.2:** ingestion from an empty catalog (on battery the engine rests
  between photos, so the time would not stand beside sprint 12's 13 min 9 s on mains
  power), memory, and anything on mains power; and what sprint 12 left out (above).

v0.3 on the same library, measured 2027-01-01 (#265), **against v0.2 on the same day**. The same X2 Elite,
Windows 11, native engines, **on mains power** (Windows' Balanced plan), nothing else measured at the same
time. Each version had its own copy of the v0.2 data folder (schema 14), in which 87,554 of the 100,000
photos were given made-up places, most around 60 of them; the library itself has none. Times are as a client sees them over
HTTP on the same machine. The v0.2 figures above were taken on battery, so it is the pairs below
that compare the versions.

| | v0.2 | v0.3 | Target |
|---|---|---|---|
| First answer after a start, NPU (12 starts) | 1.20 to 1.38 s | 1.19 to 1.25 s | 1.5 s: met |
| First search answered, NPU | 3.08 to 3.28 s | 2.99 to 3.19 s | 3 s: **missed by both**, by up to 0.2 s in v0.3 |
| First answer after a start, CPU (12 starts) | 0.72 to 0.80 s | 0.72 to 0.78 s | 1.5 s: met |
| First search answered, CPU | 2.38 to 2.44 s | 2.38 to 2.43 s | 3 s: met |
| A page of 100: start, middle, end (median) | 4.2, 4.5, 7.1 ms | 4.3, 4.5, 7.0 ms | 10 ms: met |
| The same, 95 in 100 within | 8.2, 5.5, 8.5 ms | 8.3, 5.2, 8.1 ms | |
| 60 descriptions, NPU: median, 95 in 100 | 6.7, 8.6 ms | 6.8, 8.1 ms | 100 ms: met |
| By a photo: median, 95 in 100 | 4.2, 5.0 ms | 4.3, 4.7 ms | |
| Engine memory after all of this, NPU | 1,352 MB | 1,360 MB | |
| The Windows app, from starting to photos, no search model (5 starts) | 0.73 to 0.78 s | 0.73 to 0.79 s | |

* **v0.3 is as fast as v0.2** in everything both do. The differences are what the machine varies by.
* **The miss** is the first search after a start on the NPU, which v0.2 had too: 1.7 to 2.0 s of it is the
  index and the two encoders loading, and it goes only to somebody who searches in the first seconds. On battery it was 4.3 to
  4.8 s in v0.2; v0.3 was not measured on battery. It is not changed for v0.3.
* **The upgrade.** The first start of 0.3.0 on a v0.2 catalog adds the index of places (schema 14 to 15) and
  answered after 1.2 to 1.3 s, as any other start.
* **The map, in the engine, over HTTP.** The first view of the world 63 ms, asked as soon as the engine answered, while the search
  index was still loading. Each zoom after that 1 to 25 ms the first time, and dragged 0.1 to 1.0 ms (median), 95 in 100 within 1.1 ms.
  The slowest single answers were 39 to 58 ms, a few of 800.
* **The map's groups against their target of 50 ms: met on mains, with every filter** (`measure-map`, a made-up catalog):
  the first view after a change 28 to 44 ms by the filter (median; slowest 48), another zoom under 5 ms at a country's zooms and
  13 to 19 at a street's, dragged 0.2 ms or less, and while a scan writes 28 ms, or 37 with a camera. On battery some filters pass 50 (8.5).
* **The map, moving, in the Windows app:** 60 frames a second, at 150% scaling, a 1280 by 855 window, with the map's pictures from a server on the
  same computer and real small pictures on up to 64 markers: between frames a median of 16.7 ms, 99 in 100 within 18 ms while dragged, the slowest
  19. Zooming in and out, the slowest frame was 29 ms. The map's own work was 0.1 to 0.3 ms a frame, and 14 in the slowest. Timed by temporary code in a copy of the app.
* **The map's memory.** The app: 157 MB with the grid, 306 MB after a minute and a half of moving the map. The engine, CPU, no search made:
  about 510 MB at rest, nearly all of it the search index; 590 after nine zooms; a peak of 792 MB after a thousand or more
  views in a row, and then 450 MB, where it stayed for 7,500 more. It does not grow with use.
* **Not measured for v0.3:** ingestion from an empty catalog, which v0.3 does not change; anything over HTTP on battery; the map in a browser and on a
  phone; the map's pictures from a server on the internet, where the connection sets the pace; the first launch after the machine restarts; any other machine.

v0.3.1 on the same library, measured 2027-01-01 (#287), **before and after its changes to the engine**, on
the same X2 Elite, on mains power (Windows' Balanced plan), native engines, the same data folder as above, nothing
else measured at the same time:

| | Before | After | Target |
|---|---|---|---|
| First answer after a start, NPU (6 starts) | 1.20 to 1.26 s | 0.08 to 0.10 s | 1.5 s: met |
| First search answered, NPU | 3.10 to 3.19 s | 2.43 to 2.48 s | 3 s: **met**, for the first time since v0.1 |
| First answer after a start, CPU (6 starts) | 0.71 to 0.76 s | 0.73 to 0.76 s | 1.5 s: met |
| First search answered, CPU | 2.35 to 2.74 s | 2.25 to 2.29 s | 3 s: met |
| The index is read after a start, NPU (5 starts) | 2.33 to 2.82 s | 1.23 to 1.40 s | |
| The index is read after a start, CPU (5 starts) | 1.86 to 1.88 s | 1.64 to 1.68 s | |
| A page of 100: start, middle, end (median) | 4.2, 4.5, 7.0 ms | 0.5, 1.1, 0.5 ms | 10 ms: met |
| The same, 95 in 100 within | 7.7, 5.2, 7.8 ms | 0.8, 1.3, 0.7 ms | |
| A page of one camera's photos (median) | 0.5 ms | 0.5 to 0.7 ms | |
| 60 descriptions, NPU: median, 95 in 100 | 7.0, 8.7 ms | 6.9, 8.0 ms | 100 ms: met |
| Engine, after a search and ten minutes without another, NPU | 1,325 MB, as after the search | 590 MB | |
| The same, CPU | 892 MB | 550 MB | |

* **The NPU no longer holds up the start (#224).** Asking Windows ML for Qualcomm's software took most of the 1.2 s. It is done
  behind the engine's first answers now (8.2). A search sent at once still waits for it.
* **The index and the start-up scan (#285).** Alone the index takes 0.92 to 0.98 s to read, as in v0.1 (0.95 s); beside
  the scan, which reads the same catalog, 1.14 to 1.24 s. The scan alone takes 0.4 to 0.6 s. So the scan now waits for the index (8.1), and on the CPU
  the index is back to 0.92 to 0.97 s. On the NPU it takes 1.16 to 1.33 s, since it is read beside the provider's registration instead of after it, and
  is there 1.1 s sooner for it.
* **A page (#286).** Nearly all of it was counting the photos and walking to the page; 8.5 says what is kept now. The first page
  after the catalog was written to still counts, so while a library is read in a page takes what it took before.
* **An idle encoder (#283).** What a search loads on the NPU holds about 740 MB of working set, 15 to 50 MB of it private and the rest the
  compiled models mapped from disk; on the CPU the text encoder holds 340 MB, all private. Loading again makes the next search take
  0.44 to 0.46 s on the NPU and 0.25 s on the CPU. That engine was told to let go after 6 s, not ten minutes, so as to measure it.
* **Reading the 100,000 photos into an empty catalog, NPU, on mains,** not measured since v0.1 (sprint 12: 13 min 9 s):

  | | v0.1 | Before | After |
  |---|---|---|---|
  | Hashed and with thumbnails | 6 min 6 s | 4 min 52 s | 4 min 58 s |
  | Everything searchable | 13 min 9 s | 15 min 7 s | 14 min 41 s |
  | Made searchable once the thumbnails are done | 168 photos/s | about 130 photos/s | about 137 photos/s |
  | Engine, working set while it reads: median, highest sampled, peak | 1.6 to 1.9 GB; peak 3.5 GB | 1,676, 1,965, 3,287 MB | 1,663, 2,182, 3,342 MB |
  | Engine afterwards, left alone | not recorded | 1,690 MB after 3 minutes | 578 MB once the encoders are let go of |

  The thumbnails are done a minute sooner than in v0.1 and the whole takes one and a half to two minutes longer: with them out of the way a photo takes the
  NPU longer than it did. The target of 100 photos/s is met. Why it is slower than 168 was not looked into; it was slower before the changes of v0.3.1 as well.
  The peak is the two encoders being compiled for the NPU, once per computer.
* **A page with RAW and JPEG pairs,** read straight from a made-up catalog with its count (`measure-pairs`), median at the start, middle and end:
  0.2, 3.1 and 0.2 ms for 100,000 photos of which 50,117 have a RAW behind them, where v0.2 took 5.8, 8.5 and 10.9 ms. Without pairs 0.3, 2.6 and
  0.3 ms (4.8, 6.8 and 8.9 ms). So the last page of a library of pairs no longer passes 10 ms. The first page after a write still counts.
* **What the Windows app holds** (#291, #292), at 150% scaling, the library's own thumbnails, a 1700 by 1000 window, private memory,
  **with the screen locked**, which may change what Windows gives back and when. The scrolling and the map are separate runs, each from
  a grid just opened: the map's rows have no scrolling before them, and are to be compared with the first row, not the second:

  | | Private memory | Working set |
  |---|---|---|
  | The grid, just opened | 71 to 77 MB | 143 to 152 MB |
  | After scrolling through 50 screens of it, ten seconds later | 113 to 116 MB | 188 to 192 MB |
  | After the map was zoomed in and out for half a minute | 199 to 216 MB | 274 to 292 MB |
  | Photos again, 10 to 24 seconds later | 190 to 208 MB | 264 to 283 MB |

  Scrolling through 50 screens adds about 40 MB (36 to 45). How much of it is the 300 thumbnails kept is not known; four bytes to a pixel would
  make 118. Keeping 64 MB of them instead of 300 was tried: the app held the same, with half as many kept. The map leaves
  115 to 135 MB behind, and that **is not its pictures**: a map without any left the same behind, and so did letting go of
  its pictures, of its markers, and of everything on its page, though .NET had collected every picture. It does not add up: after the map was opened four
  times it was 173 to 179 MB, in a smaller window. Neither change was made. What holds it was not found, and other scalings were not measured.
* **A cell of the grid (#293).** Selecting all with 36 cells in view takes 0.29 ms (median of 300; it was 0.33), selecting none 0.22 (0.26), and the pointer
  passing over one cell and out again 4.5 µs (7.1). Timed by temporary code in a copy of the app: NeonSift's own work, without what Windows draws after it.
* **Not measured for v0.3.1:** anything on battery; a start right after the machine restarts; a library of RAW and JPEG pairs over HTTP;
  reading the whole library in on the CPU; any other machine.

Search, measured in sprint 7 on the X2 Elite (12 cores), CPU backend, native build:

* 60 different text queries over HTTP on the same machine, a library of 360 **synthetic**
  photos: p50 21 ms, p95 30 ms. The same 60 again, from the cache: p50 0.8 ms.
* The first query after start-up took about 330 ms while the text encoder loaded.
* A large library adds the scan (2.9 ms at 100,000 photos) and nothing else: once reading
  the rows takes longer than 20 ms, a search does not wait for the index to catch up with
  the catalog (8.3). Sprint 12 measured it end to end at that size: see above.

Embedding on the CPU, measured in sprint 6 on the X2 Elite (12 cores, 6 inference threads),
SigLIP2 base float through ONNX Runtime 1.32's CPU provider:

* One photo (`EmbeddingBenchmarks`): decode the cached 1600 px preview 6.6 ms, resize to
  224 × 224 6.2 ms, image encoder about 67 ms.
* One text query: 19 ms (tokenizer and text encoder).
* Whole pipeline, native build, 360 **synthetic** 1600 × 1200 JPEGs on the internal SSD: all
  browsable after about 1 s, all searchable after 25.5 s (14 photos/s).
* Memory: peak working set 783 MB with the image encoder loaded, 42 MB after a restart that
  has nothing to embed. With the text encoder loaded as well (sprint 7, native build, 360 photos) it
  is 979 MB. Since v0.3.1 an encoder that has not been used for ten minutes is let go of (#283, above).
* **Real photos over a network share**: 298 JPEGs, scan to searchable in 65 s with no
  failures; reading the files over the link set the pace, embedding kept up.
* A 12 MP picture embedded from its cached preview and from the original: cosine 0.9993.

**How well search finds photos**, measured 2026-12-29 on the X2 Elite with SigLIP2 base float
(`measure-recall`). The set is 1,279 real photos from COCO 2017 validation, those whose own
license allows any use, made by `scripts/fetch-recall-set.ps1`; it stays out of the repository.

* **Sentences.** 6,398 descriptions, each written by a person for one photo. How often that
  photo is among the first results:

  | | first | first 10 | first 120 (all the screen shows) |
  |---|---|---|---|
  | NPU | 67.7% | **95.3%** | 99.8% |
  | CPU | 67.8% | **95.3%** | 99.8% |

  Another photo that fits as well counts as a miss. The lowest score kept (0.05) hides the
  right photo in 0.2% of these searches.
* **Single words.** The 80 kinds of object COCO marks ("dog", "traffic light"), on the NPU.
  Of the photos that could be right among the first 10, 87.1% are. Averaged over the words:

  | Lowest score kept | Right photos kept | Share of what is kept that is right |
  |---|---|---|
  | 0.03 | 95.0% | 10.0% |
  | 0.04 | 89.4% | 16.6% |
  | **0.05** | **83.3%** | **27.3%** |
  | 0.06 | 75.1% | 41.0% |
  | 0.07 | 68.2% | 56.7% |

  **0.05 stays.** Lower brings back few right photos among many wrong ones; higher hides more
  right ones, and a wrong photo at the end of a sorted list costs less than a right one that
  cannot be found. COCO marks an object however small it is, so some of what is hidden is a
  thing hardly to be seen.
* **With names searched too** (F2.1, #149), measured 2026-12-31 on the X2 Elite, CPU
  (`measure-recall --names`). The same 6,398 sentences, answered as the engine answers
  them in v0.2: the photos are in a catalog under their own file names, what the pictures
  give (at most 120, none under 0.05) is merged with what the names give by the engine's
  own merge (`SearchService.ByName`), and the pictures alone are cut the same way beside it.

  | | first | first 10 | first 120 |
  |---|---|---|---|
  | Pictures alone | 67.8% | 95.3% | 99.7% |
  | With names | 67.8% | 95.3% | 99.7% |

  **No worse: the same.** Names found something in none of the 6,398 searches, because
  every word of what is typed has to be in a photo's names for a name to find it, and a
  sentence that describes a picture is not in a file's name. These photos are named by
  number, in one folder. A library whose folders are named in words ("beach 2019") can
  have names join a short search ("beach"), which is what they are for; that case is not
  in this figure.
* **What this does not say.** The set is small: the more photos, the more of them compete for
  the first places, so these figures are for comparing models and changes over this set and
  not a promise for a library of 100,000. A common word there has far more right photos than
  the 120 shown. The model may have learned from photos like these, which are public.

#### 5.3 After v0.1

Three releases, agreed with the owner on 2026-12-29, then a list with no release. Each
release stands on the one before: albums, the map and people are all "a set of photos, shown
in the same grid, narrowed by the same filters", so the filters and selecting several photos
come first.

On 2027-01-01, with v0.3 released, the owner put a fourth theme in front of people: photos
copied from a paired phone to the computer. It is v0.4, and people and objects move to v0.5.

| Release | Theme | In one line |
|---|---|---|
| v0.2 | **Find and organize** | Reach a photo by date, drive, name or camera as easily as by describing it, and keep albums |
| v0.3 | **Map** | See and search photos by where they were taken |
| v0.4 | **Photos from your phone** | Copy photos from a paired phone into a folder on the computer, chosen by hand or as they are taken |
| v0.5 | **People and objects** | Name a person once, then search for "Mike on a beach" |

##### v0.2 Find and organize

| ID | Feature | Acceptance |
|---|---|---|
| F2.9 | **Filters without a search** | Date, drive, folder, camera and file type narrow the whole library as well as a search, with several drives, cameras or file types at once, and work with no model installed (principle 3, which v0.1 does not meet: its filters appear only once there is a search). A page of 100 filtered photos stays under the 10 ms of section 5.2 at 100,000 photos. **Built**; every page but the first after the catalog changes is under 10 ms (8.5) |
| F2.10 | **Search header that stays** | The search box and the filters in use stay on screen while the photos scroll, on a computer and on a phone. The search and its filters are in the address, so Back and a bookmark return to them. **Built** (9) |
| F2.1 | **Search by name and description** | One box finds file, folder and camera names, tags and album names (SQLite FTS5) as well as descriptions. The two kinds of score do not compare, so results are merged by rank. Names are searchable with no model installed. **Built** (8.5, 9): a word of three characters or more is looked for anywhere in a name; at 100,000 photos the index answers in under 15 ms and the whole search by name in under 16 ms with no filter chosen; within a filter, and while a scan is writing, it takes longer (8.5). |
| F2.11 | **Find duplicates** | Lists the files whose contents are identical (same `ContentHash`), grouped, with the folder and drive of each. A RAW and its JPEG are not duplicates, nor is a resized or re-saved copy. NeonSift deletes nothing: each file has **Show in Explorer** in the Windows app. **Built** (8.5, 9) |
| F2.12 | **Albums** | Select several photos and add them to an album, or to a new one; rename and delete an album; take photos out. Deleting an album never touches a photo. All of this is in the Windows app; phones and browsers see albums and cannot change them. **Built** (#170, #171) |
| F2.13 | **Tags** | Add words of your own to one photo or to a selection, in the Windows app; find or filter by them everywhere. **Built** (8.5, 9; #172, #173) |
| F2.14 | **What a person made is kept** | Albums and tags survive a moved or renamed file, a drive that is away, and a folder removed and added again. They can be exported to a file and read back in. |
| F2.2 | **RAW+JPEG stacking** | A RAW and the JPEG beside it with the same name are one tile in the grid, in results and in albums; the viewer's details list both files. **Built** (8.5; #175, #176): one photo in lists, counts, search, albums and tags; the tile says **RAW+JPEG**, and the details list each file with its kind and size. In the Windows app each file has its own **Show in Explorer** |
| F2.15 | **Folders kept up to date** | A photo added to a watched folder while NeonSift is open appears without pressing **Scan for changes**. The scan stays as the backstop, since a network share may not report changes. **Built** (#153): disks fixed in the machine are watched, and every connected folder is scanned every 15 minutes. See 8.1, "Folders kept up to date". |
| F2.19 | **A native Windows app** | NeonSift for Windows is a WinUI 3 app compiled ahead of time (11.14). It does everything the v0.1 app does, and v0.1 upgrades to it with nothing lost. F2.11 to F2.13 are built in it: photos are organized on Windows, and phones and browsers view albums and tags. |
| F2.20 | **Update check** | NeonSift says when a newer version of itself exists, and leads the person to it. It installs nothing, and looks only if the person said it may (6.5). **Built**: the shared part (#210), the Windows screens (#211), and the Android app, which compares its version with the paired computer's and asks nobody else (#212). |
| F2.16 | **Settings** | The menu is Photos, Albums and Settings; Folders, Devices, Engine and About move under Settings (section 9). **Built**, Albums with F2.12 |

Order of work:

1. **Groundwork.** A labeled photo set and a recall figure (#156; measured, 5.2), so
   that F2.1 can be judged; a model's identity covering its files (built,
   11.7); the schema for albums and tags (F2.14; built, 8.5).
2. **Filters and the header** (F2.9, F2.10, F2.16). Built.
3. **The native Windows app** (F2.19), before any new screen, so that none is built twice: the
   shared logic, the shell, browsing with selection, search and filters, settings, then the
   switch-over. The engine's part of 4 to 6 can go on alongside.
4. **Names and duplicates** (F2.1, F2.11).
5. **Albums and tags** (F2.12, F2.13, F2.14).
6. **Stacking and live folders** (F2.2, F2.15).
7. **The update check** (F2.20), after the features and before the release: the release is
   what the check will find.
8. **Spikes for v0.3 and for people** (then planned as v0.4, now v0.5), beside the rest:
   where the map comes from (11.12), and which face model (11.13).

F2.14 comes early because it changes what the catalog is. Until now everything in it could
be made again from the photos; an album cannot. Two things in v0.1 work against it: removing
a folder deletes its rows from `Assets`, and a photo that is edited gets a new `ContentHash`.
So an album can rest on neither `AssetId` nor the hash alone. How a photo is recognized
again is settled in 8.5, before the first album is stored.

##### v0.3 Map

* **F2.4 Map** — photos grouped on an OpenStreetMap map, with the same filters and search
  as the grid, and "photos near here" from an open photo. The position is already in the
  catalog (F1.3). Photos with no position are counted, not hidden without a word.
* *In the engine* (#240): areas and groups as parts of a filter, groups for a view, covers and the
  count of photos with no position; 8.5, "Photos by place", has the rules and what was measured.
* *In the Windows app* (#250 to #253): the map, its screen, and the photos on it; section 9, "The map
  in the Windows app".
* *In browsers and the Android app* (#236, #260 to #263): the same map, drawn by Leaflet; section 9, "The map in
  browsers and on the phone". Not there: *Photos near here*, *Photos in view* and *Show in a grid*.
* Trips (photos close in time and place) follow the map, or come before it if the map's
  source takes longer to settle: they need no network.
* **How photos show on the map** (decided by the owner, 2027-01-01, after trying it in `spikes/Map`).
  One photo is its own thumbnail, and choosing it opens the photo. Photos close together are a
  group: one of them as the cover, with the count. A group opens as a web of its photos around it, at most
  22 places. When there are more photos than places, the last place is a stack labeled +N that opens all of
  them in a strip under the map. A marker's count is the count it opens. (v0.3.0 opened a group of more than 22 in the strip at once: #300.)
* The map's pictures come from OpenStreetMap's server, by way of the engine, once the person
  turns the map on (11.12, decided 2027-01-01). Principle 1 says so.

##### v0.4 Photos from your phone

A paired phone copies photos to a folder on the computer, over the connection it is paired
with. Nothing of this is built. What the owner decided on 2027-01-01, what is only proposed,
and what is still open are in 11.15, which is the source of truth until there are issues; the
table is the short form.

| ID | Feature | Acceptance |
|---|---|---|
| F2.21 | **A sync folder for each paired device** | In the Windows app, **Settings**, **Devices**, each paired device has a folder that its photos are copied to, chosen there with a folder picker and nowhere else. It may be on a disk in the computer, an attached drive or a network device. No two devices have the same folder. A device with no folder can send nothing: the folder is the permission |
| F2.22 | **Copy chosen photos** | On the phone the person selects photos and copies them to the computer. Each arrives as the file it is on the phone, byte for byte, with its name and with its position |
| F2.23 | **Copy new photos** | A setting on the phone, off until turned on. While it is on, photos that are new on the phone are copied without being chosen, from the sources the person picked there. What counts as new is in 11.15 |
| F2.24 | **Copies are independent** | It is a copy, one way. A photo deleted on the phone, or a phone that is no longer paired, changes nothing on the computer. A photo deleted from the sync folder changes nothing on the phone, and is not copied again by itself |
| F2.25 | **A folder that is away** | Photos are received into a holding place on the computer and moved to the sync folder from there. While the sync folder cannot be reached, copying goes on, and the Windows app says how many photos and how much data wait to be moved. Nothing waits forever unseen, and nothing is lost when a drive is pulled during the move |
| F2.26 | **Nothing is overwritten** | A file in the sync folder is never replaced, changed or deleted by NeonSift. A photo with the name of another gets a name of its own; one that is already here is skipped, and the person is told |
| F2.27 | **What happened, said** | Each device's row says when it last copied, how many photos were copied, how many wait, how many were skipped as already here, and how many failed and why. The phone says the same of what it sent |
| F2.28 | **Folders of devices that are gone** | Removing a paired device leaves its folder and its photos. The folders that were set for copying can still be seen, with the device each was for, and an entry can be taken off the list without touching a file |

Not in v0.4: videos (NeonSift does not catalog them yet), copying away from the home network,
copying from the computer to the phone, deleting from the phone what was copied, and folders by
date inside the sync folder, which is flat.

##### v0.5 People and objects

* **F2.17 People** — find faces, group the ones that look alike, and let the person name a
  group. "Mike on a beach" is then a filter to Mike and a search for "on a beach". Naming is
  always the person's act; a wrong face can be taken out of a group.
* **F2.18 Objects** — a *kind* of thing ("red car") is already found by describing it. A
  *particular* one (our boat, the dog) starts as a tag put on by hand (F2.13); recognizing it
  in other photos is a spike, not a promise.
* Face data is made only if the person turns it on, stays on the machine, and can be
  deleted all at once; see 11.13.

##### No release yet

* **F2.3 XMP sidecar writer** — opt-in ratings/keywords round-trip with Lightroom, Capture One,
  darktable. Tags (F2.13) give it something to write; it also needs the owner's yes, since it
  writes beside the photos.
* **F2.5 Additional inference backends** — NVIDIA TensorRT-RTX first, then OpenVINO / DirectML.
  The project has no such machine to measure on.
* **F2.6 Local VLM captioning** — on-demand descriptions via ONNX Runtime GenAI.
* **F2.7 On-device mobile engine** — index the phone's own camera roll on Snapdragon Android.
* **F2.8 GPU RAW preview** — full-resolution demosaic on the GPU.
* **Near duplicates** — the same picture resized or re-saved. Left out of F2.11 on purpose.
* **Signed installers and a published Android app** — each waits for a certificate or key
  that only the owner can get (11.8).

---

## PART II — ARCHITECTURE

### 6. System shape

#### 6.1 ADR-001: headless engine + thin clients

MAUI does not support Native AOT on Windows in .NET 11 (it builds, then crashes at run time),
a browser cannot touch local volumes or the NPU, and a phone is a different machine entirely.
So the split is forced by the clients, not chosen for elegance. (WinUI 3 without MAUI does
compile ahead of time, which is part of why the Windows app becomes one: 11.14. The split
stays: browsers and phones need the engine all the same.)

* **`NeonSift.Engine`** — a headless process that owns everything stateful and
  hardware-specific: catalog, scanning, thumbnails, inference, vector index. Published as
  Native AOT.
* **Clients** — the Windows app, the MAUI app (Android, iOS later) and the Blazor Web host.
  The MAUI app and the web host render `NeonSift.UI` components. The Windows app is
  `NeonSift.Windows` since v0.2 (11.14), with WinUI screens of its own in place of
  `NeonSift.UI`. All talk to the engine through one interface, `INeonSiftClient`, and what is
  worded or worked out for the screens (`NeonSift.Presentation`) is shared by all.

```text
                      ┌───────────────────────────────┐
                      │     NeonSift.UI  (Razor RCL)  │
                      │  grid · search · inspector    │
                      └──────────────┬────────────────┘
          hosted by                  │ INeonSiftClient
   ┌──────────────────┬──────────────┴────┬─────────────────────┐
   │ NeonSift.Windows │ NeonSift.Maui     │ NeonSift.Web        │
   │ WinUI 3; its own │ Android / iOS     │ Blazor Server       │
   │ screens (11.14)  │ (pairs over LAN)  │ (LAN browsers)      │
   │ (supervises      │                   │                     │
   │  the engine)     │                   │                     │
   └────────┬─────────┴─────────┬─────────┴──────────┬──────────┘
            │ loopback          │ LAN (opt-in)       │ loopback
            └───────────────────┼────────────────────┘
                                ▼  HTTP + JSON, SSE for progress
┌──────────────────────────────────────────────────────────────────────┐
│ NeonSift.Engine   (Native AOT · win-arm64 / win-x64)                 │
│                                                                      │
│  Volumes & Scanner ──▶ Media Pipeline ──▶ Embedding Queue            │
│   volume identity       metadata           batching, throttling      │
│   size+mtime, hash      thumbnails                │                  │
│          │                  │                     ▼                  │
│          ▼                  ▼            IEmbeddingBackend           │
│      SQLite (WAL)     Thumbnail cache     ├─ QNN / Hexagon NPU       │
│          ▲                                ├─ CPU (always available)  │
│          │                                └─ vNext: NVIDIA, …        │
│   Vector Index  ◀─────────────── embeddings ──────┘                  │
│   in-memory, SIMD brute-force scan                                   │
└──────────────────────────────────────────────────────────────────────┘
```

#### 6.2 ADR-002: HTTP + JSON as the single wire protocol

The v1.0 draft proposed gRPC over a named pipe. This revision uses plain HTTP (Kestrel,
Minimal APIs, `System.Text.Json` source generation, Server-Sent Events for progress):

* The grid shows thumbnails with `<img src>`. A WebView can load those from an HTTP URL and
  cannot load them from a named pipe, so an HTTP listener exists regardless.
* Android/iOS and LAN browsers can only reach the engine over the network.
* One protocol means one contract, one set of tests, and Aspire service discovery, health
  checks and tracing work without adapters.
* Minimal APIs are a supported Native AOT path.

A named-pipe listener can be added to Kestrel later as an extra endpoint if loopback TCP ever
proves to be a measurable cost. It is not expected to be.

API sketch (versioned under `/api/v1`):

| Endpoint | Purpose |
|---|---|
| `POST /search` | Text or look-alike query with volume and date filters → hits, best first. Refusals carry a reason: 400 `invalid_query`, 404 `asset_not_found`, 409 `not_searchable`, 503 `search_unavailable` (no model, no text half, or the index cannot be read). The body is limited to 16 KB |
| `GET /assets/{id}` | One photo with what the inspector adds: volume label, folder relative to the volume, file size |
| `GET /assets?skip=…&take=…` | Paged browse, newest first, for the grid |
| `GET /assets/ids?from=…&to=…&skip=…&take=…` | The identifiers alone of the photos of that same list from one photo to another, same filters and order, at most 50,000 to an answer: what a selection from one photo to another holds (9). Where the two photos are is looked up in the same reading as the identifiers; `skip` counts within the stretch. Each answer carries a `revision` that is another one when the list is, and names in `notListed` those of the two the list does not hold. Without `from` and `to` it is the whole list |
| `GET /assets/batch?id=…&id=…` | Photos by identifier, as a page gives them, at most 200: what a copy of selected photos needs of the ones the app holds only by identifier (9) |
| `GET /albums` | Every album by name: its id, name, how many of its photos are in the library with their files there, and the newest of them as its cover. The photos of one are `GET /assets?album=…`, with any other filter (8.5) |
| `POST /albums`, `PUT /albums/{id}` | Make an album, or rename one: `{ "name": … }`, up to 100 characters, no control characters, spaces around it dropped. A name another album has, whatever the case of its letters in any alphabet, is refused with 409 `name_taken` |
| `DELETE /albums/{id}` | Deletes the album and nothing else: no photo, no file, no other album |
| `POST /albums/{id}/photos`, `POST /albums/{id}/photos/remove` | Put photos in, or take them out: `{ "assetIds": [ … ] }`, up to 50,000 in one request. The answer says how many changed, how many were so already (a photo is in an album once) and how many the library does not hold, with the album as it is now. Only the owner may change an album; a paired device may list them (6.3) |
| `GET /duplicates?skip=…&take=…` | Groups of files whose contents are identical, those whose extra copies take the most space first, with the totals (F2.11, 8.5). The owner's only |
| `GET /keep/export`, `POST /keep/import` | Albums and tags as one JSON file, and such a file read back in (F2.14, 8.5). The engine is given the file's text and never a path. Only for the owner's app on the same machine: any other caller gets 403 `local_only` |
| `GET /thumbs/{key}` | Thumbnail bytes, immutable, long cache lifetime; the key is `{content hash}_{size}` |
| `GET /map`, `POST /map`, `DELETE /map` | Whether the map is on, which server its pictures come from, whose they are (the credit every map shows) and why they are missing when they are; turn it on; turn it off. Only the owner at the computer may change it: any other caller gets 403 `local_only` (8.4) |
| `PUT /map/server`, `DELETE /map/server` | Another map server, `{ "address": …, "credit": … }`, or OpenStreetMap's again. The map is then off until it is turned on for that server. 400 `invalid_server` says what is wrong with an address. Only for the owner at the computer, like turning it on |
| `GET /map/tiles/{z}/{x}/{y}` | One picture of the map, a PNG or a JPEG. 409 `map_off` while the map is off; 503 with `Retry-After` when there is none to give for now |
| `POST /map/groups` | The photos of a view of the map, in groups (8.5): `{ "area": { "west", "south", "east", "north" }, "zoom", "filter", "photos", "perTile" }`. Each group says how many photos it holds, where to draw it and which photo is its cover; the answer also counts the photos that pass and have no position. Its `id` as `group` in a filter gives the photos it counted. `photos` is what a search found. It changes nothing (what is asked is too long for an address), asks nothing of the map's server, and a paired device may call it. 400 `invalid_view` |
| `GET /volumes`, `GET /roots`, `POST /roots`, `DELETE /roots/{id}` | Volume list, add/remove watched folders |
| `GET /ingestion/events` | SSE stream of ingestion status |
| `GET /system` | Active backend, model, capabilities, version |

#### 6.3 Security model

The engine exposes a private photo library, so the defaults are closed:

* Binds to **loopback only** by default, on an ephemeral port, with a random per-launch bearer
  token that the supervising Windows app passes to its own HTTP client.
  As built in sprint 9: the token is `Engine:Token` (at least 32 characters, or the engine
  refuses to start), sent as `Authorization: Bearer`. Everything under `/api` answers 401
  without it, compared in constant time and with no detail; `/health` stays open and says
  nothing about the library. The app makes a new token each time it starts the engine, so
  a restarted engine does not honor the old one. The port is chosen by the system
  (`http://127.0.0.1:0`) and the engine prints it on its standard output for the app to
  read. The token is handed to the engine in its environment, which other processes of the
  same user can read: it keeps out other users, browsers and pages, not a program already
  running as the same person. An engine started with no token (by hand, or in tests) stays
  open on loopback and logs a warning that it is.
* The web view gets thumbnails from an address only the app answers
  (`https://thumbs.neonsift.invalid/`); the app fetches them from the engine itself, so the
  page never holds the token or the engine's address either.
* **LAN access is opt-in.** Enabling it starts a second listener and shows a pairing
  code / QR. A paired device gets a long-lived, revocable token.
* TLS on the LAN listener with a self-signed certificate pinned at pairing time.
* Blazor Web reaches the engine over loopback and proxies thumbnails, so browsers never see
  the engine token.
* Naming a folder path is held tighter than anything else: the web host offers and accepts
  the add-folder form only on a connection that comes from loopback (`HostLocality`), and
  refuses when the address is unknown. It reads the connection, not a forwarded header, so
  the web host must not be put behind a reverse proxy or port forward on the same machine.

As built in sprint 10 (LAN access and pairing):

* **Off by default, and a launch setting.** `Engine:Lan:Enabled=true` is read when the
  engine and the web host start. Nothing in the API turns it on, so nothing a page or a
  paired device can do opens the machine to the network. With it off, neither process
  listens anywhere but loopback and the web host answers a connection from elsewhere with
  403 and nothing more.
* **Two callers.** The *owner* holds the launch token and is only ever on loopback. A
  *device* holds its own token. The engine lets a device read and search (an explicit list
  in `TokenGate.DeviceMay`: system, volumes, folders, photos, the list of albums,
  thumbnails, the map, its pictures and its groups (positions a device already reads with each photo),
  ingestion status and events, search, and its own entry); everything else is 403, so an endpoint added
  later is closed to devices until it is put on the list.
* **The engine's LAN listener** (`https://<any address>:7311`, `Engine:Lan:Port`) takes
  device tokens and the pairing claim, and nothing else: the launch token is refused there
  even when right, `/health` is not found, and an engine started with no token is still
  closed to the network. It tells a LAN request by the port it arrived on. This listener is
  for the Android app of sprint 11.
* **Browsers go through the web host** (`https://<any address>:7321`, `Web:LanPort`). A
  browser that is not on the engine's machine and has not paired is sent to a plain pairing
  page and gets nothing else: no screen, no live connection, no thumbnail. Pairing sets a
  cookie (`__Host-`, HttpOnly, Secure, SameSite=Strict, a year) that holds the device's
  token encrypted with the web host's data-protection key. From then on the web host calls
  the engine *as that device*, with that token, so the engine's rules and its list of
  devices are the only ones there are; the web host never lends a device the launch token.
  A paired browser sees no Devices screen and nothing that adds, removes or scans folders.
* **The owner is a loopback connection under a loopback name.** The web host takes a
  connection from loopback for the owner only when the name the browser asked for is
  `localhost`, a name under it, or a loopback address (`HostLocality.IsThisMachinesName`);
  anything else from loopback is 403. Without this a page on any web site could point its
  own name at 127.0.0.1 (DNS rebinding) and reach the library through the person's browser.
  It reads the connection and the name, never a forwarded header.
* **Pairing.** The owner asks for a code on the Devices screen: six digits, good for five
  minutes and for one device, kept in memory only. Wrong guesses are counted per address:
  after five from one address that address is refused without the code being looked at,
  and after twenty in all the code is withdrawn. Every refusal looks the same. The web host
  counts too, per browser address, and stops passing guesses on after five, since the
  engine sees the web host's own address for all of them. The QR holds `https://<address>:7321/pair#<code>`; the code is
  after the `#`, which a browser does not send, so it is in no request log.
* **Device tokens** are 256 random bits. The catalog keeps only their SHA-256 (migration
  005), with the device's name, when it paired and when it was last seen.
* **Removing a device** takes effect at once: its token stops working and requests it has
  open, the event stream included, are ended. Its browser is back at the pairing page.
* **The certificate** is self-signed (ECDSA P-256, five years), made on first use and kept
  as `lan-certificate.pfx` in the data folder; the engine and the web host use the same
  one. One that is damaged, has lost its key or has under thirty days left is replaced
  at start, and each host logs a warning that says why, because the fingerprint changes.
  The Devices screen shows its SHA-256 fingerprint. *A browser cannot pin it*: the
  person sees the browser's warning once and can compare the fingerprint by hand. Pinning
  at pairing time is what the Android app does (below).
* **The installed Windows app's switch** (sprint 11). Devices has *Turn on access from
  other devices* and *Turn off*. The switch is the app's own, through `IHostShell`, and
  never a call to the engine: the app writes the choice to `app-settings.json` in the data
  folder and starts its engine again with or without `Engine:Lan:Enabled`. A page in a
  browser has no such switch, and the engine API still has none. The installed app does
  not start the web host: other devices reach it with the NeonSift app, and browsers on
  other devices are served only when NeonSift is run from source through the AppHost.
* **The Android app** (sprint 11) is a paired device of the engine itself, on the engine's
  LAN listener; no web host is involved.
  * *Pairing.* Devices shows a second QR, for the app, holding
    `neonsift://pair?host=<addresses>&port=<port>&cert=<fingerprint>#code=<code>`
    (`PairingLink` in `NeonSift.Contracts`; literal addresses only; the code after the
    `#`, as in the browser's link, the part least often kept by whatever reads the QR). The phone's own camera
    reads it and opens the app, so the app has no camera permission and no scanner in it.
    Any app or page can open such a link, so the app does nothing with it until the person
    presses *Pair*, and it says which computer the link names. Typed by hand instead
    (address, port, code), the app first makes a connection only to read the certificate,
    sends nothing over it, and shows the fingerprint to compare with the one on Devices.
  * *Pinning.* Every connection the app makes is completed only with the certificate
    whose SHA-256 was given at pairing (`ServerPin`); names and dates on the certificate
    are not looked at. A different certificate at the computer's address is refused before
    the code or the token is sent, and the app says so in those words. The pin is the
    whole certificate, so when the engine renews it (30 days before its five years are
    up) every paired phone is refused and must pair again; the app's message names that
    cause too. Pinning the key and keeping it across renewals would avoid this and is
    not done yet.
  * *What the phone keeps:* the computer's addresses, the port, the fingerprint and the
    device's token, together in Android's store for secrets (`SecureStorage`, a Keystore
    key). The app is excluded from Android backups, and cleartext traffic is off in its
    manifest. Its permissions are the network and, from Android 17, the local network
    (`ACCESS_LOCAL_NETWORK`): without the person's yes to that one, every connection to
    the computer times out as if nothing were there (found on the phone in sprint 11).
    The app asks when it first needs the network, says so in words if the answer is no,
    and tries nothing until it is yes. If the store fails after the computer has
    already paired the phone, the app says so and asks for the phone to be removed on
    the computer, since its token is then held nowhere.
  * *Pictures* reach the page the way they do in the Windows app: the page asks for them
    at an address that does not exist and the app answers from its own client, so the page
    never holds the address or the token. They are answered `no-store`: nothing of the
    library is kept on the phone, and forgetting the computer leaves no pictures behind.
  * *Removed, or out of reach.* A 401 from the engine means the device was removed: the
    library goes and the app offers to pair again. No answer, when the app starts or
    while the library is open, means *Your computer is not answering*, retried every five
    seconds, with *Forget this computer* beside it; the library comes back by itself. A
    connection attempt that runs out of time counts as no answer, as a refusal does: a
    computer that is off refuses nothing (found on the phone in sprint 11, where the
    library stayed up over an engine that was gone). Why an address did not answer goes to the phone's own log, never the token. *Forget this computer* (on Engine) deletes what
    the phone keeps; the computer lists the phone until it is removed there, because a
    device cannot remove devices.
* **Closed in sprint 12:** one device guessing wrong could withdraw a code from the person
  pairing. It now uses up its own five guesses and no one else's. Twenty wrong
  guesses in all still withdraw a code, so four addresses can do it, and one device can
  have several (IPv6 gives it as many as it likes): the limit makes the nuisance harder
  and an accident impossible, not more. Whoever does it gains nothing, a code being one
  in a million, and the owner asks for another.
* **Seen on a real listener (sprint 12):** with access from other devices off, each host is
  started by its own listener code on a real port and asked on every other address of the
  machine; it answers on loopback only (`ListenerTests` in both test projects). With access
  off a host listens where its `urls` setting says, which the app and the AppHost always
  set to loopback; someone who starts the engine by hand with another address has chosen it.
* **Left as it is, on purpose:** the phone pins the whole certificate, so when it is renewed
  (every five years) each phone pairs again. Pinning the key would save that at the price
  of a key that never changes. A removed device's open event stream is not cut: the next
  request of any kind is refused, and the phone's watcher reconnects within seconds and
  learns it then.
* No endpoint ever returns or accepts an absolute file-system path from a remote client.
  One endpoint accepts a path at all: `POST /api/v1/roots`, because the engine has to be told
  which folder to watch. It answers the owner on loopback only (never a paired device), accepts only a plain absolute path
  to an existing folder (no `\\?\` or `\\.\` device paths), and only reads. Responses carry the
  volume and a path relative to it, plus the volume's mount point (`E:\`).

#### 6.4 Aspire's role

Aspire is the **inner dev loop**, not the shipping topology.

* `NeonSift.AppHost` starts the engine and web host, wires service discovery, and gives us the
  dashboard for logs, traces and metrics (scan rate, queue depth, embeddings/sec, search
  latency are all emitted as OpenTelemetry metrics from day one).
* As built in sprint 9, the Windows app is in the AppHost as an ordinary project resource
  named `app`, started by hand from the dashboard so that running the AppHost for the web
  host does not also open a window. Given the engine's address and the token, it uses that
  engine and starts none of its own. The app sends no telemetry to the dashboard yet (the
  engine's and the web host's are there).
* **`Aspire.Hosting.Maui` was not adopted** (decided in sprint 11). What it gives a device
  is the engine's address through service discovery, and the phone does not want that
  address: it reaches the engine as any paired device does, at the computer's LAN address,
  with a token it got by pairing and a certificate it pinned. Giving it the loopback engine
  and the launch token instead would make development exercise a path no installed phone
  uses. The integration is also still in preview, and in spike #25 the phone's telemetry
  did not reach the dashboard. The phone's dev loop is the AppHost with
  `NeonSift__Lan=true` and `dotnet build src/NeonSift.Maui -t:Run`; `app` under the
  AppHost is the Windows app, `NeonSift.Windows`.
* The earlier plan for devices, kept for the record: MAUI targets are registered through `Aspire.Hosting.Maui` so the Windows app and Android
  emulator show up in the dashboard and receive the engine address. Spike #25
  (`spikes/AspireMaui`) confirmed this for Windows on .NET 11: service discovery, logs and
  traces all work, and the app is started from the dashboard, not with the AppHost. The
  integration is still in preview. Android was confirmed on a phone too, except that the
  phone's telemetry does not reach the dashboard.
  Dev Tunnels are not used, because a tunnel publishes the engine on a public URL. Instead
  `scripts/dev-phone.ps1` attaches the phone over wireless debugging or USB and forwards the
  phone's `localhost:5310` to the engine with `adb reverse`, so the engine stays on loopback.
* As built in sprint 10: `NeonSift__Lan=true` in the environment of the AppHost starts the
  engine and the web host with LAN access on (off otherwise), for trying pairing from a
  second device against the development catalog.
* The MAUI project must not inherit a single `TargetFramework` from `Directory.Build.props`;
  that breaks restore for a multi-targeted project (found in spike #25). Since the switch
  (11.14) it has one target, Android, which it names itself, and it is not in the solution:
  building and testing everything else needs no workload.
* In production there is no AppHost: the Windows app launches and supervises
  `NeonSift.Engine.exe` (start, health-check, restart, shut down on exit).

As built in sprint 9 (`NeonSift.EngineHost`, used by the app):

* **Start.** The engine runs hidden, with its port chosen by the system, a new token, and
  its output kept in `logs\engine.log` under the data folder (4 MB, one older file kept,
  the token never written). The app waits for the address, then for `/health`.
* **Health.** `/health` every 5 s; three misses in a row and the engine is replaced. An
  engine that exits is noticed at once.
* **Restart.** After half a second, doubling to 30 s. Five failures in a row without one
  run of a minute, and the app stops trying and says so, with *Try again* and where the log
  is. Calls made while the engine is coming back wait for it (up to 30 s) and do not fail.
  Measured on the X2 Elite: an engine killed under the running app was answering again in
  0.8 s. The catalog is SQLite in WAL mode and a killed engine loses nothing that was
  committed; photos it was part-way through are picked up again by the pipeline.
* **Stop.** Closing the window closes the engine's standard input, which the engine takes
  as the word to stop (`Engine:StopWhenInputCloses`); it is killed only if it has not gone
  in 10 s. As a backstop the engine is in a Windows job object that ends it if the app dies
  without saying anything, so an engine is never left behind holding the catalog.
* **One at a time.** A second launch on the same data folder brings the first window
  forward and exits (a named mutex per data folder; the window is found by its class and
  title, so an Explorer window open on a folder called NeonSift is not mistaken for it).
* **Faults in the supervision itself** (anything that is not one of the failures above)
  count as a failed start: logged, retried, and shown with *Try again* if they keep
  happening. A listener that throws on a state change is logged and the rest still hear.
* **WebView2's profile** was kept in `webview` under the data folder in v0.1, not beside
  `NeonSift.exe`, so the app's folder could be somewhere it cannot write. The native app has
  no web view: the first time it starts it removes that folder (`OldWebViewProfile` in
  `NeonSift.EngineHost`), and only when WebView2's own `EBWebView` folder is inside it. It
  held the embedded browser's cache and settings and nothing of the person's.

#### 6.5 The update check

F2.20, #208. The guide promises that only three things cross a network, each only when the
person turns it on. This is a fourth, so each part of it was the owner's to decide
(#209, decided 2026-12-31):

* **Where it asks.** The project's public releases on GitHub: one request for the newest
  release (`https://api.github.com/repos/mikelor/NeonSift/releases/latest`), with no
  account and no token. Nothing is sent but the request: no version, no identifier, no
  count of photos; the client names itself `NeonSift` and nothing more. GitHub sees the
  computer's internet address, as any website does. From the answer three things are read
  and nothing else: the tag, whether it is a draft or a pre-release, and the release's
  page, which is used only if it is a page of this project's releases.
* **Off until answered.** The person is asked once, the way the search model and the NPU
  are offered. Until they answer, and whenever the switch is off, no request is made, not
  by **Look now** either: the button is not offered while the switch is off.
* **How often.** At most once a day, when the app starts, and when **Look now** is
  pressed. A look that failed is not counted, so a computer that started with no network
  looks at its next start. A clock set back does not hold the check off.
* **On finding one.** The app says the version and opens the release's page in the
  browser. It downloads and installs nothing (the MSI is not signed, so a silent install
  is not on the table). **Not this version** stops the app from mentioning that version by
  itself; **Look now** still says it.
* **What a version is.** The build's `NeonSiftVersion` against the release's tag, by the
  rules of Semantic Versioning 2.0 (semver.org): three numbers, a pre-release after a
  hyphen, and build details after a plus sign that are not compared. The Semver package
  (MIT) reads and compares them; *asked for by the owner (2026-12-31)* in place of a
  comparison written here. *Decided by the owner (2026-12-31):* a version is always
  written with its three numbers, in the app (`0.2.0`) and in a release's tag (`v0.2.0`,
  from v0.2.0 on; the release workflow finds `v0.2.md` for it). Two things are read that
  the rules leave out: the "v" in front of a tag, and a missing patch number, because the
  first release is tagged `v0.1`. A pre-release (`v0.3.0-rc.1`) or a draft is not offered; an older, equal or
  unreadable answer says nothing.
* **Failure.** No network, a refused request, a rate limit, an answer that is not what
  was expected: logged, and nothing on screen unless the person pressed **Look now**,
  which then says that it could not look.
* **The Android app** does not ask GitHub. The phone already talks to the paired computer, which tells it which version of the
  phone app goes with it; the phone needs no internet access for this. The phone already
  says when the computer's NeonSift is older than it; the two notices are one notice now
  ("In the Android app", below).
* **Not part of this:** the engine, which ships inside the app, and the search model,
  which has its own offer.

The shared part lives in `NeonSift.Presentation` (`Updates.cs`, #210): `ReleaseVersion`
(parsing and comparing), `UpdateFeed` (the address, reading the answer, the request),
`UpdateSchedule` (when a look is due), `UpdateChoices` with `UpdateSettingsFile` (the
switch, the last look and a skipped version, in `update-check.json` in the app's data
folder, written whole or not at all; an unreadable file means not asked yet; a change is made
to the file as it is at that moment, so a switch turned off or a version skipped while a look
is under way is kept), `UpdateChecker`
(one look, with the clock, the store and the request passed in) and `UpdateText` (the
words). No test opens a network connection.

**In the Windows app** (#211). `Backend` makes the one `UpdateChecker`, with an `HttpClient`
of its own that keeps no cookies and follows at most five redirects: the request is the
app's, and the engine neither makes it nor hears of it. A look runs off the window's thread.
What is shown when is `UpdateScreen`, which is tested.

* **The question** is an `InfoBar` over the photos, beside the offers of the search model
  and the NPU, with what a look sends as its text: **Yes, look** and **Not now**. It is
  there until it is answered and never after. No request is made before the answer. It
  waits its turn: while the search model or the NPU is offered it is not put, so a first
  start is not three questions deep.
* **The look** is made once as the window opens, and once more on **Yes, look**. It does
  not wait for the engine.
* **A newer version** is a second `InfoBar` in the same place: the version, **See what is
  new** (a link to the release's page, opened by the browser) and **Not this version**.
  Its close button puts it away until the app is started again on a later day. It is shown
  by the choices as they are at that moment, so a version turned down in Settings is gone
  from over the photos too.
* **Settings, About** has the switch, what a look sends, when it last looked, and **Look
  now**, which is there only with the switch on and always answers: newer, newest, or
  could not look. A choice that could not be saved is said beside the switch. The look
  that was asked for is kept by `Backend`, not by the screen: the About screen is made anew
  when the engine starts again, and whichever one is there when the answer comes says it,
  once. A second press while a look is under way joins it.
* **Aloud:** an `InfoBar` is announced by a screen reader as it opens. The line beside
  **Look now** and a failure to save are said with `Live.Say` when the person's own action
  changed them, and not on coming to the screen. When a bar goes, the keyboard goes to the
  screen under it, or to **Look now**.
* `scripts/check-app-opens.ps1` starts on a data folder of its own and never answers the
  question, so the app asks nothing of the network while it is checked.

**In the Android app** (#212). The app and the computer's NeonSift are built together and
carry one version, so the computer's own version (`SystemInfo.Version`, which
`GET /api/v1/system` has always given a paired device) is the version of the app that goes
with it. No endpoint was added and no request leaves the local network: what is new is
one more request to the paired computer for that version each time Photos is opened.

* **What is compared** is `PairedVersions.Notice` in `NeonSift.Presentation`, which is
  tested: the app's version against the computer's, by the same `ReleaseVersion`. An app
  that is behind is told **A newer version of this app goes with your computer**; an app
  that is ahead is told **NeonSift on the computer is an older version** and to update it
  there first. It is one notice with two forms, so the phone never asks for both; the same
  version, or one that cannot be read, says nothing. The line under **Filters** that says
  the computer cannot filter stays: it is about one thing that did not work, and it says
  the same thing to do.
* **Where it is shown.** `VersionNotice` in `NeonSift.UI`, over the photos, and only when
  the host says the screens are in an app on a paired device (`HostContext.App`, which the
  Android app sets and nothing else does). A browser runs the computer's own screens and
  is told nothing.
* **Where it leads.** **How to get it** opens the user guide's section on the phone app in
  the browser, which says where the signed APK is (the release page, 11.8); the app
  downloads and installs nothing. It was written when the app was not published, and is
  left as it is: the guide is one step from the download and says how to install it.
* **The switch** is on the app's About screen, with its promise: the app asks nothing of
  the internet for this. It is **on until turned off** and is not asked about first, which
  is where it differs from Windows: the question there is asked because a look sends a
  request to GitHub, and here the only request is to the computer the phone is already
  paired with. With it off that request is not made either. The switch is one button with
  the role of a switch, named by its heading, so pressing it leaves the keyboard on it.
  **Not this version** is kept for the two versions it was said of (the app's and the
  computer's), so the notice comes back when either changes, and an app replaced by one
  newer than the computer is told that the computer is now behind. The keyboard then goes
  to the search bar. Both are kept as `update-check.json` in the app's own data
  (`UpdateSettingsFile`), which is not in Android's backups.

The user guide's "What stays on your machine" has the fourth entry, "Newer versions"
under "About NeonSift" says how it works on Windows, and "The phone app and other devices"
says what the phone does.

### 7. Solution layout

```text
NeonSift/
├── NeonSift.slnx
├── Directory.Build.props         # LangVersion, Nullable, TreatWarningsAsErrors, analyzers
├── Directory.Packages.props      # Central package management
├── global.json                   # Pin the .NET 11 SDK
├── docs/
├── eng/licenses/                 # What the license inventory cannot read from a package
├── scripts/                      # publish-app, build-installer, license-inventory
├── src/
│   ├── NeonSift.AppHost/         # Aspire orchestration (dev only)
│   ├── NeonSift.ServiceDefaults/ # OTel, health checks, resilience for Engine and Web
│   ├── NeonSift.Contracts/       # DTOs + JsonSerializerContext; no dependencies
│   ├── NeonSift.Client/          # INeonSiftClient + typed HttpClient implementation
│   ├── NeonSift.Engine/          # Native AOT host
│   │   ├── Api/                  # Minimal API endpoints
│   │   ├── Catalog/              # Volumes, scanner, hashing, SQLite persistence
│   │   ├── Media/                # Metadata, decode, thumbnails
│   │   ├── Inference/            # IEmbeddingBackend, model manifest, preprocessing,
│   │   │   └── Backends/         #   tokenizer; Qnn/ and Cpu/ implementations
│   │   └── Search/               # In-memory vector index
│   ├── NeonSift.EngineHost/      # Starts and looks after the engine process (used by Windows)
│   ├── NeonSift.Presentation/    # Wording, paging, live updates: what every client's screens share
│   ├── NeonSift.UI/              # Razor class library (was "NeonSift.Shared")
│   ├── NeonSift.Maui/            # The Android app (paired); not in the solution, built by itself
│   ├── NeonSift.Windows/         # The Windows app (WinUI 3, Native AOT) with its engine, 11.14
│   └── NeonSift.Web/             # Blazor Server host for LAN browsers
└── tests/
    ├── NeonSift.Engine.Tests/    # Unit + integration (CPU backend, temp SQLite)
    ├── NeonSift.Presentation.Tests/  # What the screens share, with no browser
    ├── NeonSift.UI.Tests/        # bUnit component tests
    └── NeonSift.Benchmarks/      # BenchmarkDotNet: vector scan, hashing, decode
```

Notes:

* `NeonSift.UI` depends only on `NeonSift.Presentation`, `NeonSift.Client` and
  `NeonSift.Contracts`. It never knows whether the engine is local or remote.
* `NeonSift.Presentation` knows no UI framework, neither Blazor nor WinUI, and is held to the
  ahead-of-time compiler's rules, since the native Windows app is compiled with it. What
  belongs to a page in a browser stays in `NeonSift.UI`: the search in the address
  (`SearchAddress`) and what the page may ask of its host (`HostContext`, `IHostShell`).
* Native AOT is a goal for the engine, not a gate on progress. CI builds and tests it under
  the JIT on every push and runs an AOT publish with zero trim/AOT warnings as a separate job.
* Backends are compiled in and selected at run time. Native AOT cannot load managed plugin
  assemblies dynamically, so "pluggable" means a clean interface and a registration list, not
  drop-in DLLs. Split backends into their own projects when the second vendor arrives.

### 8. Engine design

#### 8.1 Ingestion pipeline

Bounded `Channel<T>` stages with independent concurrency, so slow I/O and slow inference do
not block each other, and each stage's result is persisted before the next begins:

```text
Discover ──▶ Stat ──▶ Hash ──▶ Metadata + Thumbnail ──▶ Embed ──▶ Index
 (walk)    size+mtime  XxHash128   persisted: browsable    NPU     searchable
           unchanged?  seen hash?
           → skip      → relink, reuse thumbnail + embedding
```

* An asset is **browsable** after the thumbnail stage and **searchable** after embedding.
  The UI shows both counts.
* Each asset carries a pipeline state in SQLite, so a crash or an unplugged drive resumes
  where it stopped.
* `XxHash128` (`System.IO.Hashing`) is the content hash: fast, in-box, no native dependency.
  It is not cryptographic, which is fine for dedup of a user's own files.
* **Relinking.** When a newly found file hashes to an entry on the same volume whose own file
  is gone, that entry takes over the new path and keeps its id, so nothing downstream is
  redone. A copy whose original still exists stays a second entry with the same hash.
* The queue into the first stage is unbounded, so the walk finishes at the speed of directory
  listings and the status can report how much is left; the queues between stages are bounded.
  The exception is the queue into the embedding stage: embedding is by far the slowest step,
  and a bound there would make browsing wait for it, so it takes whatever the thumbnail stage
  hands over (`IPipelineStage.HoldsBackEarlierStages`).
* **Discover and Stat are one pass** over directory listings (`FileSystemEnumerable`); no file
  is opened before the hash stage. Junctions, symbolic links and system folders are not
  entered. Cloud placeholders (OneDrive Files On-Demand) are counted but never read, because
  reading one downloads it.
* **Battery and heat** (`Power/`, sprint 8). Embedding is the one thing the engine does at
  full power for minutes to hours, so it alone is held back; scanning, thumbnails and search
  are not. `EmbedThrottle` reads the machine's state at most every two seconds:
  battery saver on, or Windows limiting the processor to half or less for heat, and
  embedding stops (photos wait at browsable, nothing is recorded against them, the status
  says `paused` with `battery saver` or `heat`); on battery, or with any thermal limit, each
  photo is followed by a rest as long as the whole step took (reading and resizing the
  picture as well as the model), which halves the load on any backend, and
  the `processing` status says why. `PowerWatcher` looks every five seconds while nothing
  is running, and starts a run for the photos left waiting once embedding is let go.
  `Engine:Throttle = off` turns all of it off. The power source comes from
  `GetSystemPowerStatus`; heat from the "Thermal Zone Information" performance counters
  ("% Passive Limit" of zones that report a temperature), which need neither elevation nor
  WMI. On the X2 Elite the counters are readable (one zone that reports no temperature is
  ignored), but the machine never got hot enough in testing for Windows to limit the
  processor, so the heat path is proven by tests with a stand-in probe and not yet by a
  real hot machine.
* **One bad file never stops a run.** A file that cannot be read is marked failed with the
  stage and error type (no path) and tried again on the next run. A walk that breaks off
  (drive unplugged) keeps what it found and marks nothing missing.
* **Offline is not missing.** An unplugged drive and an emptied folder look the same to a
  directory listing and to a failed read. So before a file is marked missing or failed, the
  run checks that its volume is still the one mounted there; if not, the volume is left alone
  for the rest of the run and its assets keep their pipeline state. `VolumeMonitor` polls the
  mounted volumes (every 5 s, `Engine:VolumePollSeconds`) and starts a scan when a known
  volume with watched folders returns, under any drive letter. Polling was chosen over
  `WM_DEVICECHANGE` / `CM_Register_Notification` because the engine has no window and those
  report devices, not volumes: a card reader keeps its device and drive letter when the card
  is pulled, and a network share raises neither.
* **The scan at start-up waits for the search index** (v0.3.1, #285), for ten seconds at most. Both read the whole
  catalog, and the first search waits for the index (5.2). What is new in the folders is so found up to a second and a half later. A scan
  a person asks for in that time does not wait. One that `LiveFolders` would ask for does: it begins to watch every folder at the
  start, which counts as a change, and would otherwise scan two seconds later whether or not the index was read.
* **Folders kept up to date** (v0.2, F2.15, `LiveFolders`, #153). While the engine runs,
  a scan follows by itself once changes under a watched folder have settled.
  * *A change only asks for the scan there already is.* Windows reports changes under a
    folder (`ReadDirectoryChangesW`, through `FileSystemWatcher`, one watch per watched
    folder with everything under it). Nothing is worked out from the changes themselves:
    the scan compares listings with the catalog, so a change that is missed, reported twice
    or reported for the wrong name costs nothing, and moves, renames and pairs are handled
    by the code that already handles them. A rescan of 100,000 unchanged files takes under
    a second (5.2), which is what makes this affordable.
  * *When.* 2 s after the last change (`LiveFolders.Quiet`), so a thousand photos copied in
    are one scan; and no later than 30 s after the first (`Longest`), so a copy that takes
    an hour shows what has arrived so far. The service looks once a second. A scan asked
    for while one runs is run after it.
  * *Which changes.* Names, sizes and dates of last writing; not dates of last access, so
    the engine reading a photo is not a change. A change to something that is not a photo
    by its name (a sidecar, a log) is passed over; something new or renamed that is a
    folder counts, since a folder moved in is reported alone. For something deleted it can
    no longer be asked whether it was a folder: it counts unless its name ends like a
    file's, one to ten letters after the last dot (`.tmp`, `.xmp`), so that the files other
    programs delete all day under a watched profile do not each start a scan. A folder
    with such a name (`Photos.old`) that is deleted is found by the scan every 15 minutes
    (`FolderChange.Matters`).
  * *The engine's own folder.* A watched folder may hold the engine's data folder (a
    watched user profile). Changes under it are passed over, or every thumbnail written
    would start a scan; and the scan does not walk into it, or thumbnails would be listed
    as photos and get thumbnails of their own (`FolderChange.IsWithin`, in the watch and in
    `Scanner`). Before this the scan did list them, once for each press of **Scan for
    changes**.
  * *The watched folder renamed.* A watch follows the folder, not its name: when the
    watched folder is renamed, moved on its disk or replaced, Windows reports nothing and
    goes on reporting from wherever the folder is now. So at every look each watch is
    asked whether the folder at its path is still the one it holds (volume serial and file
    index, `GetFileInformationByHandle`, the folder opened for no access for the length of
    the question). If not, it is let go of, a scan follows, and what is at the path now is
    watched.
  * *A folder above a watched folder cannot be renamed.* Windows refuses to rename or move
    a folder while anything under it is open, and a watch is an open handle: with
    `D:\Photos\2024` watched, `D:\Photos` cannot be renamed while the engine runs. The
    watched folder itself and what is in it can. Nothing short of not watching avoids
    this (a watch on the whole volume would, and would be told of every change on the
    disk). It is accepted, and said in the user guide and the release notes. *Decided by
    the owner (2026-12-31):* watching stays on by default, with a switch in **Settings** to
    turn it off, the next bullet.
  * *The switch* (v0.3.1, #218), **Settings**, **Folders**, **Keep folders up to date**. `DELETE /api/v1/roots/watching` lets go of
    every watch before it answers, so the folder above can be renamed at once; `POST` watches again. Both, and the `GET` that says which it is, are for the
    person at the computer: a paired device is refused, and its screen has no switch. The choice is a file in the data folder that is there only while
    watching is off (`folder-watching-off.txt`, `FolderWatchingChoice`), written before anything changes. With watching off every
    connected folder is still scanned at start, when a drive returns, every 15 minutes and when asked. The answer says how many minutes it is
    (`FolderWatching.ScanEveryMinutes`, 0 for none), so that the note under the switch promises only scans that come. `Engine:LiveFolders=false` goes before the
    choice: the switch is then off and cannot be used, and says why.
  * *A file still being copied* is read as it is, and may fail or be read short. When the
    copy ends its size or date changes, which is a change, and the scan that follows reads
    it again because size or date differ from what was stored.
  * *A flood, or a lost watch.* More changes than the 64 KB buffer holds are reported by
    Windows as an overflow: that counts as a change, and the scan finds whatever they
    were. A watch that fails (the folder was removed, the disk went away) is let go of
    and a scan follows; the folder is watched again at the next look, every 5 s, if it is
    there. A folder that cannot be opened is logged once and scanned like an unwatched one.
  * *Ejecting a drive.* A watch is an open handle on the folder, and an open handle is
    what makes Windows refuse to eject a drive. So only volumes fixed in the machine are
    watched: not removable media, not a network share or substituted drive (no volume
    name), and not a disk that says it can be unplugged while the machine runs
    (`IOCTL_STORAGE_GET_HOTPLUG_INFO`; a USB disk calls itself a fixed drive), nor one
    that will not say. The alternative, closing the handle when Windows asks
    (`CM_Register_Notification` with the handle), needs the watch's own handle, which
    `FileSystemWatcher` does not give out; it would mean writing the watch by hand, and is
    left until someone needs changes on a USB disk within seconds. Some internal bays
    report that they can be unplugged; folders there are treated like those on a USB disk.
    A volume is asked once, when it is first seen connected, not at every look.
  * *Every connected folder is scanned every 15 minutes*, watched or not, counted from
    the last scan this service asked for (`Engine:ScanEveryMinutes`, 0 for never; a value
    that is not a number is logged and 15 is used). For folders that are not watched this
    is how changes show; for watched ones it finds what no watch reported. A share's
    listing over the network costs more than a local one and wakes a sleeping disk, so
    this is not more often; it is the same scan a returning drive starts.
    `Engine:LiveFolders=false` turns all of this off; the switch in **Settings** turns off only the watches.
  * *The screens.* A scan that finds a file gone, back or renamed moves no count, so
    `Idle` carries `Changes`, the number of scans since the engine started that found
    something changed, and `LibraryWatcher` raises `ContentChanged` when it moves.
  * *Drives that go and return.* Every look brings the watches in line with the watched
    folders that are connected: a folder added, or whose drive is back, is watched (and
    scanned once, for what changed while nobody watched); one removed, or whose drive left,
    is let go of.
  * *Nothing is written.* The watch reads; the volume is opened for no access at all, for
    the length of one question.
  * *Measured* (`measure-watch`, Snapdragon X2 Elite on mains, internal NVMe SSD, 100,001
    files in 195 folders): opening the watch 3.1 ms; held 30 s with nothing changing,
    16 ms of processor against 16 ms for the same process with no watch, no changes
    reported; +160 KB private memory and 8 handles; told of a new file in 0.3 ms (median
    of 20, slowest 2.9 ms). In the compiled app a photo copied into a watched folder of
    600 was in the grid 2.2 s later. Not measured: the service's own look every 5 s (two
    reads of small catalog tables), and anything on a disk that is not an SSD.
* **A drive that does not answer is away.** Windows can take most of a minute to say that a
  network share's server is gone, and every list of photos needs to know which drives are
  there. So each drive is asked on its own, all at once, and one that has not said what it is
  within 4 s counts as away until it does (`VolumeCatalog.LongestLook`). While its answer is
  out it is not asked again. Before this, browsing stood still for as long as Windows waited,
  and the share was not shown as away. The scan itself still waits on such a drive.
* **Metadata + Thumbnail** (`ThumbnailStage`) decodes each original once, at preview size,
  and from that one decode stores the metadata, the preview and the grid thumbnail, then
  marks the asset thumbnailed. Content that already has thumbnails (a duplicate, a moved
  file) is not decoded. It runs on half the cores (at most 8). A file that cannot be decoded
  is failed with `thumbnail: codec not installed`, `thumbnail: cannot decode` or
  `thumbnail: unreadable`; it is tried again when the file changes, when it was unreadable,
  or when a codec for its format has appeared since. A thumbnail the engine could not write
  to its own cache is `thumbnail: could not be stored`: never the photo's fault, never
  "missing", and tried again every run.
* **Embed** (`EmbedStage`, sprint 6) decodes the cached preview, never the original, resizes
  it to the model's input and stores the vector against the content hash; every asset with
  that content becomes searchable in the same transaction. So the original is read once in
  its life, photos on an unplugged drive are still embedded, and a duplicate or a moved file
  costs no inference. Two workers: the backend runs one inference at a time, itself across
  half the cores, while the other worker prepares the next picture.
  * *No model, no failure.* Without a usable model the stage does nothing and photos wait at
    "browsable". **Engine** in the UI says which model is expected and what is missing.
  * *A photo the model cannot embed stays browsable.* Its state does not change; the reason
    is recorded as `embed: inference failed` or `embed: preview unreadable`, which stops the
    same engine trying again, and each engine start clears those reasons for one more try.
  * *A model that never works is not blamed on the photos.* If inference fails for three
    pictures in a row before any has succeeded, embedding is switched off until the next
    start and the reason is reported once, through `GET /system`; no photo is marked. One
    or two failures followed by a success are the photos' own and are recorded as such.
    The CPU backend reports a native library that will not load the same way as a model
    that will not run, so neither stops a run.
  * *A preview missing from the cache* sends the content back to the thumbnail stage.
  * At start-up, before the first run, `EmbeddingReconciler` brings states into line with
    the stored vectors for the model in use: photos embedded by another model go back to be
    embedded, content that already has a vector is recognized, and vectors of content no
    photo has any more are deleted.
* Stages after discovery implement `IPipelineStage` and run in registration order; each gets a
  bounded queue and its own workers, and each run first picks up what earlier runs left.
* Throttling: pause embedding on battery saver or thermal throttling; reduce to a trickle
  while the user is actively searching; resume on AC.

#### 8.2 Pluggable inference

The rest of the engine sees only this:

```csharp
namespace NeonSift.Engine.Inference;

public interface IEmbeddingBackend
{
    /// Stable identifier, e.g. "qnn-htp", "cpu", "nv-tensorrt-rtx".
    string Id { get; }

    /// Cheap check: is the hardware, driver and runtime present on this machine?
    BackendAvailability Probe();

    /// Encoders may be loaded on first use: indexing never needs the text encoder.
    ValueTask<IEmbeddingSession> LoadAsync(ModelManifest model, ModelStore store, CancellationToken ct);
}

public interface IEmbeddingSession : IAsyncDisposable
{
    int Dimensions { get; }
    int MaxImageBatch { get; }

    /// Input: preprocessed NCHW float pixels. Output: L2-normalized vectors, row-major.
    ValueTask EmbedImagesAsync(ReadOnlyMemory<float> pixels, int count,
                               Memory<float> destination, CancellationToken ct);

    ValueTask EmbedTextAsync(ReadOnlyMemory<int> tokenIds,
                             Memory<float> destination, CancellationToken ct);
}
```

* **Selection.** `Engine:Backend = auto | qnn-htp | cpu`. `auto` probes in priority order
  (NPU, then GPU, then CPU) and falls back if session creation fails. The active backend is
  reported by `GET /system` and shown in the UI. A backend asked for by name is used or
  reported as the problem; it is never quietly swapped for another.
* **Model manifest.** A small JSON file next to each model: id, version, embedding dimensions,
  input size, normalization constants, tokenizer, default similarity threshold, and the ONNX
  file to use per backend. The default is one float export for every backend; a quantized
  variant can be listed for chips where it is clearly faster. Similarity thresholds are
  model-specific — CLIP and SigLIP score on very different scales — so they belong here and
  not in the API contract.
* **Shared code.** Image preprocessing (resize, crop, normalize) and text tokenization live
  above the backend, so every backend produces comparable vectors.
* **Cross-backend consistency.** The same weights run through different providers and
  quantizations give close but not identical vectors. A test asserts that recall of the NPU
  model against the FP32 CPU reference stays above a threshold, so a library indexed on the
  NPU can still be queried on CPU.

As built in sprint 6 (CPU only; the NPU backend is sprint 8):

* `Embedder` is the one door to inference for the rest of the engine: it picks the backend,
  loads the model the first time something is embedded, and does the shared preprocessing
  and tokenizing. `CpuBackend` (`Inference/Backends`) wraps ONNX Runtime's built-in provider
  with `Engine:InferenceThreads` threads (default: half the cores) and normalizes every
  output itself. Nothing outside `Inference/Backends` references ONNX Runtime; its errors
  surface as `InferenceException`. With one backend, `auto` has nothing to fall back to yet.
* **Model folder.** `Engine:ModelsDirectory`, by default `models` inside the data directory;
  the Aspire AppHost points development runs at the repository's Git-ignored `models/`.
  A `manifest.json` in that folder describes what it holds; without one the engine expects
  the model it was built for (`Inference/Manifests/default.json`, embedded). Start-up checks
  that the files the chosen backend needs are present and exactly the stated size, which
  catches a download that stopped half way without hashing 1.4 GB at each start. The check
  is per use: embedding photos needs only that backend's image encoder, so a missing text
  encoder, tokenizer or another backend's files do not hold indexing up; the Engine page
  then says search will not work (`SystemInfo.SearchProblem`). Size is all that is checked:
  a damaged file of the right size is not caught, which is left for the model downloader to
  close by verifying a hash once per download. A manifest's `id` and `version` name the
  vector space, and the catalog trusts them: whoever writes a `manifest.json` for different
  files or preprocessing must give it a new `version`, or old and new vectors would be
  compared with each other. Only a changed dimension count is refused. Paths in a manifest
  are relative and cannot leave the folder.
* **The model.** SigLIP2 base patch16-224, Apache-2.0, the float ONNX export from Qualcomm AI
  Hub (`siglip2-float/`), with the model's own SentencePiece file (`siglip2-tokenizer/`,
  Apache-2.0). No model file is in the repository or in a build: the engine downloads the
  files when the person at the computer asks (see "How the search model is obtained"
  below), or they are put in the models folder by hand.
* **Preprocessing** (`ImagePreprocessor`) is the model's reference: squash to 224 × 224
  without cropping, with Pillow's bilinear filter (a triangle filter widened by the reduction
  factor), scaled to 0..1; the 0.5/0.5 normalization is inside the graph. A fixture test holds
  it to within one level in 255 of Pillow's output.
* **Tokenizing** (`TextTokenizer`): lower-case, SentencePiece ids, the end token, padding to
  64, cut at 63 tokens plus the end token. A checked-in list of reference ids from the
  model's own tokenizer is the test.
* Tests that need the real model (tokenizer ids, CPU inference) are skipped where it is not
  installed, which includes CI; everything else runs against a fake backend.

As built in sprint 8 (the NPU backend):

* **`QnnHtpBackend`** (`Inference/Backends`, id `qnn-htp`) runs both encoders on the Hexagon
  NPU through ONNX Runtime's QNN execution provider. Since sprint 15 the provider is not
  bundled: Windows installs it, after the person has accepted Qualcomm's license (decision
  11.3 and "How the QNN provider is obtained" below). The NPU device is named
  outright with `AppendExecutionProvider(env, devices, options)`, and
  `session.disable_cpu_ep_fallback` is always on: the whole graph runs on the NPU or the
  session fails. It uses the same float export as the CPU; the NPU runs it as FP16.
* **`OrtSession`** is what the CPU and NPU backends share: one inference at a time, each
  encoder loaded when first needed, normalizing, releasing native memory. A backend only
  says how each encoder's session is made.
* **Probe.** Not ARM64, Windows older than 24H2, the license not accepted, Windows not
  having the provider, or no NPU device listed by `GetEpDevices()` after registering it:
  each is a reason in words. Probing loads no model, writes nothing and downloads nothing;
  until the license is accepted it does not call Windows ML at all.
* **Chosen behind the start** (v0.3.1, #224). Registering the provider takes most of a second, so where it is to be
  asked for (the license accepted, and not asked yet: `IEmbeddingBackend.IsProbeSlow`) the engine answers first and
  chooses its backend behind that. Every other start chooses before it listens, as before.
  * `GET /system` says `"backend": "starting"` meanwhile (`SystemInfo.BackendStarting`); the Engine page shows
    "starting…" and asks again every second. The ingestion status, which has no such word, says `none`.
  * *Whatever needs the backend waits for it* (`Embedder.Settled`): a search, and the embedding stage of a run. Neither takes the CPU
    because the NPU is not there yet. Scanning, hashing and thumbnails do not wait. It is settled once the vectors stored have been checked against the
    model chosen (`EmbeddingReconciler`), which follows the choice.
  * *A registration that fails* ends as it did: `auto` takes the CPU and says why in `backendNote`; `qnn-htp` asked for by
    name is the problem shown. An engine that closes meanwhile waits for what is writing to the catalog, and for nothing else:
    a search that waits is let go as soon as the engine is told to close, because the web server stops first and waits for its requests.
  * *The status is said again* once the vectors have been checked, between runs. It may have been published with the count of
    searchable photos from before, and where no scan follows, a screen that only listens would keep that count.
* **An encoder nobody uses is let go of** (v0.3.1, #283, `IdleEncoders`). Once a minute the engine looks whether the image or
  the text encoder has gone unused for ten minutes (`Engine:IdleEncoderMinutes`, a day at most, 0 to keep them), and if so closes its session. Not while a run is
  under way, whatever the clock says, and never in the middle of an inference, which holds the session. The next search or
  new photo loads it again and says nothing of it. The backend stays the one that was chosen. A reload that fails is that search's error, and for a photo it is not
  the photo's fault: it is not marked as failed, and after three in a row embedding stops with the reason shown. What each holds is in 5.2.
* **Compiled models** (`ContextCache`) live in `npu-cache` inside the data directory:
  `{model}-{hash}/{image|text}/context.onnx` and the binary the provider writes beside it
  (181 MB and 541 MB for this model). The hash covers the model's id, version and encoder
  file sizes and when each was last written, the ONNX Runtime version, the provider's
  library (its file version and size, so an update from Windows compiles again), and the
  processor, so any of them changing compiles again. (The
  manifest gives sizes, not contents; the time written is what catches a file replaced by
  another of the same size.) A compiled model is written into a
  folder of its own and renamed when complete, so a write cut short is never loaded; one
  the provider refuses is deleted and compiled again, never a reason to fall back. Folders
  of other models or versions are removed when a model is loaded, on the understanding
  that one engine owns its data folder.
* **Selection and fallback** (`Embedder`). `auto` lists the backends that can run here and
  have their files, NPU first, and uses the first. The NPU backend loads both encoders
  before it hands out a session, so a model the NPU refuses, in either half, is known while
  there is still a choice: `auto` then moves to the CPU, logs it, and reports it. It also
  means no search ever waits on a compile. The price is paid once per machine: the first
  run waits for the text encoder too (about 4.5 s more), and the text encoder is in memory
  whether or not anyone searches. `GET /system` carries
  `backendNote` (each backend passed over, with its reason), which the Engine page shows
  under the backend's name. A backend asked for by name is the whole list. On the CPU
  the text encoder is still loaded at the first search; if it fails then, search says so
  (503) and embedding goes on, since by then photos have been embedded with that backend.
  Since v0.2 `auto` falls back only to a backend with the same image encoder files: other
  files are another model (11.7), and swapping would embed the whole library again.
  Falling back happens while loading and never after: a backend that loaded and later
  fails to run (a driver reset, say) is not swapped for another behind the user's back.
  Photos fail as they would for any inference error, and when nothing has yet worked
  embedding stops with the reason shown, until the engine is restarted.
* **One vector space for both backends.** The NPU and CPU run the same weights and give
  vectors that are close but not equal. `CrossBackendRecallTests` holds them to it on the
  real hardware (figures below), and that is what lets a library be embedded partly on one
  and partly on the other, and queried from either, under one model version. A backend
  that fails that test would need a model version of its own. Different files for the two
  backends are different models without anyone having to say so (11.7).
* **`Engine:Npu:PerformanceMode`** sets the provider's `htp_performance_mode`
  (`burst` by default, the fastest of those measured below). A value the NPU does not know
  is refused by name; the provider on its own would only warn and carry on.

Measured in sprint 8 on the X2 Elite (12 cores, 64 GB), ONNX Runtime 1.32 with the QNN
provider 2.9, SigLIP2 base float, `burst` mode unless said otherwise:

* **Whole pipeline, native build, on mains power**, 360 **synthetic** 1600 × 1200 JPEGs on
  the internal SSD, scan to all searchable: **3.8 s on the NPU** with the compiled model
  already cached (95 photos/s; three runs, 3.7 to 3.9 s) against **25.0 s on the CPU**
  (14 photos/s) the same day. Since both encoders are loaded before the first photo
  (changed in review), it is 4.0 to 4.1 s from the cache (89 photos/s), and the first run
  on a machine, which compiles both (4.2 s and 4.5 s), takes 11.8 s in all.
* **One photo** (`NpuEmbeddingBenchmarks`, taken **on battery**): image encoder 3.8 ms,
  against about 67 ms on the CPU; the whole of `EmbedImage` is 10.0 ms, so reading and
  resizing the cached preview (6.2 ms) is now most of the cost, as 5.2 predicted. Text
  encoder 2.0 ms against about 20 ms.
* **Performance modes**, image encoder / text encoder, on battery: `burst` 3.8 / 2.0 ms,
  `sustained_high_performance` 4.4 / 2.5 ms, `balanced` 5.9 / 2.8 ms, `power_saver`
  7.0 / 3.1 ms. Power drawn in each mode was not measured, so `burst` is the default on
  speed alone, and on battery the engine halves the load by resting (8.1) and leaves the
  mode alone.
* **Start with the cache**: image encoder ready in 0.3 to 0.45 s, text encoder in 0.2 to
  0.3 s. Once the model is loaded the first search takes 50 to 90 ms, later ones 3 to 4 ms;
  a search that is the first thing an engine is asked waits for the load (0.55 s measured
  when it loaded the text encoder alone). 60 different text queries over
  HTTP on the same machine: p50 2.8 ms, p95 4.2 ms (CPU, sprint 7: 21 and 30 ms).
* **Compiling** takes about 4 s for the image encoder and 5 s for the text encoder, once
  per machine and model. It is also where the memory goes: peak working set 1.7 GB while
  the image encoder compiles and 3.4 GB while the text encoder does. From the cache it is
  about 1.1 GB at peak while embedding with both encoders loaded (580 MB with the image
  encoder alone, before the change above; most of it is the compiled model mapped from
  disk: 136 MB was private with both loaded and idle), and 75 MB after a start with
  nothing to embed.
* **Closeness to the CPU** (`CrossBackendRecallTests`, 48 synthetic scenes and 12
  queries): cosine between a picture's NPU and CPU vectors 0.9997 on average, 0.9988 at
  worst; for text 0.9998 and 0.9997; a score never differs by more than 0.0043, a tenth of
  the 0.05 threshold. Top-5 results against the all-CPU answer: 97% all on the NPU, 95%
  with pictures from the NPU and the query from the CPU, 98% the other way round, 96% over
  a library embedded half on each. The test fails below
  0.995 cosine, above a score error of 0.02, or below 90% recall.
* **Float or quantized.** Spike #26 had the quantized `w8a16` export at 3.0 ms per image
  against 3.8 ms for float, with cosine to the float CPU reference of 0.997 on average and
  a worst score error of 0.027, half the threshold. With 6 ms of every 10 spent outside
  the model, 0.8 ms buys nothing that would pay for that; the float export stays, and one
  model file serves both backends. The quantized export was not run through the engine.
* **Publish size.** The `win-arm64` engine goes from about 45 MB to 281 MB without
  symbols: `QnnHtpPrepare.dll`, which compiles models on the machine, is 194 MB of it.
  `Genie.dll` and `QnnGpu.dll` are left out of the publish. The `win-x64` engine carries
  none of it and stays at 46 MB; run on a Snapdragon PC it says the NPU needs the ARM64
  build and uses the CPU. (Sprint 15: the ARM64 engine no longer carries Qualcomm's
  libraries and is 53 MB; see "How the QNN provider is obtained".)

Known and not chased further:

* Loading from the cache logs "compiled model is supported but suboptimal. Consider
  recompiling" from ONNX Runtime, even for a model compiled seconds earlier by the same
  libraries. Cached and freshly compiled sessions measure the same, so it is taken as the
  provider's stock answer and not as a reason to compile at every start.
* The embed stage still runs two photos at a time, as tuned for the CPU. On the NPU the
  model is 4 ms of a 10 ms step, so more workers preparing pictures might go faster; not
  measured.
* Not measured: the Snapdragon X Elite (no machine), a library of real photos on the NPU,
  power drawn per performance mode.

QNN backend sketch (as planned in sprint 2; the code above is what was built):

```csharp
internal sealed class QnnHtpBackend : IEmbeddingBackend
{
    public string Id => "qnn-htp";

    private const string Provider = "QNNExecutionProvider";

    // QNN is a plugin provider. After its library is registered, the NPU shows up as an
    // ORT device. This is also the availability check: GetAvailableProviders() never lists QNN.
    private static List<OrtEpDevice> NpuDevices() => OrtEnv.Instance().GetEpDevices()
        .Where(d => d.EpName == Provider && d.HardwareDevice.Type == OrtHardwareDeviceType.NPU)
        .ToList();

    private static SessionOptions CreateOptions(string contextCachePath, bool strictNpu)
    {
        var options = new SessionOptions();

        // Select the device explicitly. This overload is the only one that both targets the
        // plugin provider and accepts provider options.
        options.AppendExecutionProvider(OrtEnv.Instance(), NpuDevices(), new Dictionary<string, string>
        {
            ["htp_performance_mode"] = "sustained_high_performance", // "burst" on AC, user opt-in
        });

        // Compile the QNN graph once, then load the cached context on later starts.
        options.AddSessionConfigEntry("ep.context_enable", "1");
        options.AddSessionConfigEntry("ep.context_file_path", contextCachePath);

        // Strict mode fails instead of silently running unsupported ops on CPU.
        // On in tests and benchmarks, off by default for end users.
        if (strictNpu)
            options.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");

        return options;
    }
    // Probe() and LoadAsync() omitted.
}
```

Confirmed by spike #22 (`spikes/QnnAot`) under Native AOT. Two forms that look right do not
work with the plugin package: `AppendExecutionProvider("QNN", options)` throws, and
`SetEpSelectionPolicy(PREFER_NPU)` works but cannot carry provider options. The NPU needs
fixed input shapes, but not a quantized model: spike #26 ran the float SigLIP2 export on the
NPU (as FP16) at 3.8 ms per image, against 3.0 ms for the quantized one.

**Context cache.** Compiling a model for the NPU takes 4 to 5 seconds per encoder. With the
`ep.context_*` session options the compiled context is written once and later sessions load in
under 200 ms. The cache is keyed by model hash and QNN version and lives in the app's data
folder. `OrtModelCompilationOptions.CompileModel` is not used: it failed on the quantized
encoder.

**How the QNN provider is obtained** was open decision 11.3. It was decided on 2026-12-27
to bundle the `Qualcomm.ML.OnnxRuntime.QNN` package, and that was reversed on 2026-12-28
(sprint 15) after the owner read Qualcomm's AI Stack License: NeonSift does not distribute
Qualcomm's libraries. As built:

* The engine references `Microsoft.Windows.AI.MachineLearning` (Windows ML) and nothing of
  Qualcomm's. Windows ML carries ONNX Runtime 1.30.1, which the CPU backend now runs on
  too, so there is still one ONNX Runtime in the process. That makes the engine's target
  framework `net11.0-windows10.0.19041.0`.
* **`INpuProvider`** (`Inference/Npu`) is the only thing that touches Windows ML's
  `ExecutionProviderCatalog`; `WindowsMlNpuProvider` is the real one. `InstallAsync` is
  `EnsureReadyAsync()` on the `QNNExecutionProvider` entry: Windows downloads it if the
  machine does not have it, keeps one copy for all apps and updates it. `Register` is
  `TryRegister()`: a provider that is missing is a reason in words, never fetched. One that
  is installed but not yet loadable by the process (`NotReady`) is prepared first with the
  same `EnsureReadyAsync()`, waited on for 30 seconds at most because it is on the engine's
  way up. Microsoft's documentation says that call downloads when the installed copy is
  older than the catalog's minimum, so "nothing is fetched at start" holds before
  acceptance and is not promised after it. A provider whose library Windows does not name
  is not registered, since the compiled models are keyed by that file.
  Before the catalog is touched, the engine's own ONNX Runtime is loaded through .NET:
  Windows ML's library asks Windows for `onnxruntime.dll` by name, and in a run from the
  build output (native files under `runtimes\`, not beside the executable) Windows would
  otherwise answer with its own old copy in System32, which cannot register the provider.
  Found by the owner's first real download on 2026-12-28; the published engine has its
  native files beside it and was not affected. No automated test covers it: it needs an
  NPU and a fresh process, which CI has not got.
* **`NpuConsent`** is one file in the data directory, `npu-licence-accepted.txt`, holding
  when the person agreed and an identifier of what the screen showed them (`TermsShown`).
  A note for other terms than the ones shown now does not count, so changing what the
  screen says or points to asks everyone again. NeonSift cannot see Qualcomm change its
  license. Without it the backend's probe returns "not set up" before any
  call into Windows ML, even on a machine where another program has already had the
  provider installed.
* **`NpuSetupService`** and `GET`, `POST`, `DELETE /api/v1/system/npu`: the state
  (`unavailable`, `offered`, `declined`, `installing`, `failed`, `restart-needed`,
  `accepted`), accept,
  and withdraw. Accepting writes the consent and starts the install in the background;
  the state is polled. Accept and withdraw are answered only for the owner on loopback
  (`local_only` otherwise), and paired devices are refused all three by the token gate.
  A request that carries `Origin`, or a `Sec-Fetch-Site` other than `none`, is refused as
  well: an engine started by hand has no token, and without this a web page open in the
  owner's browser could post the acceptance for them. Withdrawing deletes the consent and
  stops waiting on an install still running; Windows keeps whatever it has installed. A
  consent note that cannot be written or removed is the `failed` state, and in the first
  case Windows is asked for nothing.
* The embedder chooses its backend when the engine starts, so a provider installed during
  a run is used from the next start (`restart-needed`). Starting the engine never installs.
  The Windows app, which started the engine, starts it again itself
  (`IHostShell.RestartEngineAsync`, the supervisor's `Restart`): when an install the card
  was watching finishes, and when the NPU is stopped while in use. A card that finds
  `restart-needed` already there asks first, with a button. A browser's host did not start
  the engine, so there the card still says to close NeonSift and open it again.
* **The offer on first run.** `NpuOffer` on the Photos page shows one line at the engine's
  own machine while the state is `offered`. "Set it up" goes to the card on the Engine
  screen, where the license is said before anything happens; nothing is asked of Windows
  from the line itself. "Not now", and stopping the NPU later, are the same `DELETE`: it
  writes `npu-declined.txt`, the state becomes `declined`, and the app does not bring the
  NPU up again by itself. The Engine screen offers it in both states; accepting removes
  the note.
* **Engine screen.** `NpuSetupCard` is the accept screen, shown only at the engine's own
  machine: whose software it is, that Windows downloads it from Microsoft, and that
  setting it up means agreeing to use it under Qualcomm's license. The license text cannot
  be shown or linked: Qualcomm publishes it only as the LICENSE.pdf inside its Neural
  Processing SDK download, which is what Microsoft's notice says, so the screen says that
  and links both. The button is "Set up the NPU" (owner's decision on the review of #135).

Measured 2026-12-28 on the Snapdragon X2 Elite (issue 129): the real float encoders through
Windows ML's QNN provider, CPU fallback disabled, burst mode: image 3.85 ms median, text
1.95 ms; cosine to the CPU's vectors 0.99982 and 0.99978. The Native AOT engine, published
and started on a scratch catalog: accept, restart, `qnn-htp` in use, 60 synthetic photos
embedded and a text search answered; the engine's own NPU tests (recall against the CPU
included) pass. The CPU backend's move from ONNX Runtime 1.32.0 to 1.30.1 changes no
stored vector: the same 60 photos embedded by the engine from `main` and by this one, on
the CPU of this machine, gave byte-identical vectors for all 60, and the x64 engine (run
under emulation here) gave vectors with cosine 1.000000 to them and the same search
order. So the model id and version stay. A provider update from Windows changes the NPU's
vectors no more than the NPU differs from the CPU, which decision 7 in section 11 already
allows under one model id; the compiled models are made again when it happens. Not
measured: a first install where Windows has to download the provider
(this machine already had it), so its size, time and failure modes are known only from
Microsoft's documentation; and Windows 11 before 24H2.

What Qualcomm's license is for an end user is not as clear as one would like: Microsoft's
Windows ML notices say only to read the license in Qualcomm's SDK download. The screen
says so in those words and links the notice and the SDK's page. Windows ML itself, like the Windows App SDK the app already
carries, is under Microsoft's license terms (an indemnity to Microsoft from whoever
distributes it, and a clause allowing it to send Microsoft diagnostic information); the
owner accepted those on 2026-12-28. Watching the engine's connections five times a second
through an accept, a restart, embedding and a search showed only its own loopback
listener; a sampler cannot rule out a short-lived connection, and that check has not been
made with a packet capture.

**How the search model is obtained** (sprint 15; open decision 11.9). NeonSift carries no
model. The engine downloads the one its embedded manifest describes, and this is the only
request the engine ever makes to a server:

* **`ModelSource.BuiltIn`** (`Inference/Fetch`) fixes, in the build, where the files are and
  what each must be: Qualcomm AI Hub's `siglip2-onnx-float.zip` (release v0.70.0, 1.40 GB,
  on its public storage at Amazon S3) with the four entries wanted from it, and
  `tokenizer.model` from `google/siglip2-base-patch16-224` on Hugging Face (4 MB); each
  file's exact size and SHA-256. Neither needs an account. The hashes were taken on
  2026-12-28 from the files the engine had been running on since sprint 6, which match
  the archive entry by entry. Nothing in configuration or in the models folder can change
  an address or a hash. A models folder whose own `manifest.json` describes another model
  is not offered a download (`unavailable`): `ModelSource.Covers` requires the same id
  and version and every needed file at the same path and size.
* **`ModelFetcher`** downloads to `.download` inside the models folder, a file at a time,
  the small one first so a server that says no says it before the large download. A
  download that stopped is carried on with a range request from the bytes already there.
  The archive is unpacked entry by entry to a `.part` file while its SHA-256 is computed,
  and a file is moved into place only when the hash matches; target paths come from the
  build, never from the archive. An archive that is not a zip or holds a wrong file is
  deleted, so the next try starts clean. Free space is checked first (about 2.9 GB at the
  peak: the archive and the unpacked files together). A server that sends nothing for 60
  seconds is given up on, with what arrived kept. Requests carry a `User-Agent` of
  `NeonSift` and nothing else: no cookie, no account, nothing about the catalog. The
  servers see the machine's address, which the screen says. Redirects are followed, five
  at most and never from HTTPS to HTTP: on 2026-12-28 the storage address answered
  itself, and Hugging Face redirected once to its content network (`us.aws.cdn.hf.co`).
  The screen and the guide say that too. Whichever host sends, the bytes are held to the
  hash. A busy server (429, 5xx) on a resumed request costs nothing of what arrived; only
  an answer about the range itself (416, or a range other than the one asked for) starts
  the file again. A file being unpacked when something stops it is removed; the archive
  is kept, so a stopped download can leave up to 1.4 GB in `.download`.
  Only what is downloaded is hashed: a file already in the models folder at the right
  size is left as it is, as `ModelStore` has always judged files by size (the review of
  #63); the guide's words were narrowed to match.
* **`ModelSetupService`** and `GET`, `POST`, `DELETE /api/v1/system/model`: the state
  (`unavailable`, `offered`, `declined`, `downloading`, `failed`, `restart-needed`,
  `installed`), start, and "not now"/stop. They are guarded exactly as the NPU's are:
  the owner on loopback, no `Origin`, and refused to paired devices by the token gate.
  "Not now" writes `model-declined.txt`; stopping keeps the partial download. There is no
  consent file: the Apache license asks nothing of someone who only uses the model, a
  model put there by hand must go on working, and the request itself is the yes.
* The embedder looks for its model when the engine starts, so a model fetched during a
  run is `restart-needed`; the Windows app starts the engine again itself when a download
  the card was watching finishes, as it does for the NPU.
* **Screens.** `ModelSetupCard` on the Engine screen, only at the engine's own machine:
  whose model it is (Google's SigLIP 2, Apache 2.0), that the copy is Qualcomm AI Hub's
  export, for which AI Hub lists the same license and states no separate terms, the size,
  and which servers are contacted and what they see. `ModelOffer` is the one line on the
  Photos page while the state is `offered`.
* **Measured** on the Snapdragon X2 Elite PC (12 cores, 64 GB), Native AOT ARM64 engine,
  2026-12-28, on a fast connection: the whole download and unpack took about a minute,
  and all five files matched their hashes. The engine started again reported the model
  installed with the CPU backend. A second download through the Engine screen in a
  browser was stopped at 217 MB and asked for again, and carried on from there to the
  end. Not measured: a slow or metered connection, and a drive that is nearly full.

#### 8.3 Vector index

Brute-force scan over one contiguous array. At these sizes it beats an ANN index on
simplicity, gives exact results, and filters trivially.

| Representation | Bytes / asset (768-d) | 100k assets | 500k assets |
|---|---|---|---|
| FP32 (in memory) | 3,072 | 307 MB | 1.5 GB |
| FP16 (at rest in SQLite) | 1,536 | 154 MB | 768 MB |
| INT8 scalar-quantized (option) | 768 | 77 MB | 384 MB |

* **Store FP16, scan FP32.** .NET 11 added hardware FP16 for *scalar* `Half` arithmetic, but
  `TensorPrimitives` only vectorizes element types that `Vector<T>` supports, and `Half` is not
  one. A `Half` dot product would run element by element. So embeddings are persisted as FP16
  to halve disk and load I/O, widened once at load (`TensorPrimitives.ConvertToSingle`), and
  scanned as `float` with `TensorPrimitives.Dot`, which is NEON/AVX-vectorized.
* **Parallelism.** Partition the array across cores and merge per-partition top-K heaps.
  Vectors are L2-normalized, so dot product is cosine similarity.
* **Filters.** A parallel array of small per-row facts (volume index, capture day, flags) lets
  volume and date filters be applied inside the scan without touching SQLite.
* **Updates.** Append-only with tombstones; compact occasionally. New embeddings are
  searchable immediately.
* **If memory matters later.** INT8 quantization with a NEON dot-product kernel, re-ranking
  the top few hundred in FP32. Decide by benchmark, not up front.

The benchmark project compares FP32, FP16 and INT8 scans on real hardware before any of this
is locked in.

As built in sprint 7 (`Search/`):

* **`VectorBlock`** holds the vectors as FP32 in chunks of 4,096 (12.6 MB at 768-d). It is
  only ever added to, so growing copies nothing, a scan can read while photos arrive, and
  there is no array-size ceiling on the library.
* **`IndexSnapshot`** is the index as one search sees it. It has one row per searchable
  *photo* (asset id, vector slot, volume, capture day), sorted by slot. Two files with the
  same content share a slot and one dot product, and each is a hit of its own, as each is a
  photo of its own in the grid. `Scan` splits the rows across cores above 8,192 rows, keeps a
  top-K heap per part and merges them; equal scores come in asset order, so the answer is
  the same every time. Volume, date range, a photo to leave out and the lowest score are
  tested before the dot product.
* **`SearchIndex`** keeps that in step with the catalog, which stays the only truth. The
  vectors are read once (in the background at start-up, or by the first search) and after
  that only the ones not yet seen. The rows are read again whenever the catalog has been
  written to since the last look (`CatalogDatabase.WriteVersion`). That is one query, so a
  moved, deleted or newly embedded photo and a removed folder need no hook of their own.
  On a small library that read is quick and a search waits for it, so it sees every change.
  Once it takes longer than 20 ms (185 ms at 100,000 photos) a search no longer waits: it
  answers from the rows it has and the read happens behind it, no more often than every ten
  times its own cost and at least every two seconds while searches keep coming. A photo
  made searchable a moment ago can then be missing from one answer, which says that it may be (`IsBehind`), and a
  search that asks for all there is (`UpToDate`) waits; a deleted one never
  appears, because hits are read from the catalog. The first load reads into a fresh block
  that is kept only when complete, and both it and the row read stop when the engine does.
  A row whose hash, volume or stored vector cannot be read is left out and counted in the
  log, and the rest stay searchable.
  Vectors of content no photo has any more stay in memory until the next start; nothing
  points at them.
* **`SearchService`** turns a request into a query vector (the text encoder, or the stored
  vector of the photo for a look-alike search, which then leaves that photo out), scans,
  and reads the hits from the catalog, so a photo deleted since the index last looked is
  never returned. The vectors of the last 64 text queries are kept, so the same words again
  cost no inference. With no lowest score given, a text search uses the model's own
  threshold from its manifest; a look-alike search uses none.
* Not built: tombstones and compaction (the rows are simply read again), and INT8. The
  benchmark below is why.

Scan benchmark (`VectorScanBenchmarks`), X2 Elite, 12 cores, one query against 100,000
vectors of 768 dimensions, best 60 kept:

| Vectors held as | All cores | One core | Memory at 100k |
|---|---|---|---|
| FP32 (what the index does) | 2.9 ms | 10.3 ms | 307 MB |
| FP32, one volume in ten and one year in three | 0.19 ms | | |
| FP16, widened as it is read | 4.9 ms | 32.0 ms | 154 MB |
| INT8, integer dot product | 0.68 ms | 1.5 ms | 77 MB |

FP32 on all cores is already three times inside the 10 ms target, so it stays. FP16 in
memory would halve the memory and cost time on every search. INT8 is four times quicker and
a quarter of the memory, but its ranking is approximate, and nobody has measured how many
of the right photos it loses on this model; with the text encoder taking about 19 ms of
every new query, the 2 ms it would save is not what a person waits for. It is worth coming
back to for a 500,000-photo library, with a recall measurement and an exact re-score of the
best few hundred.

Keeping in step (`SearchIndexBenchmarks`, same machine, a catalog of 100,000 searchable
photos): reading every vector at start-up takes 0.7 s (1.0 s the first time in a process),
and reading the rows again after a write takes 185 ms. Start-up does not wait for it.

**Filters in the scan (v0.2).** A search takes the same `PhotoFilter` as the grid (8.5), and
the scan skips the photos it leaves out before comparing anything, so the best 120 are the
best of those that pass and not what is left of the best 120 of all. Each row holds small
numbers for its volume, camera, file type and folder in place of names; a filter is
translated into those numbers once for each search. A row grew from 24 bytes to about 32,
so 100,000 photos take 0.8 MB more beside their 307 MB of vectors.

The benchmarks again, with the filters in (X2 Elite, 100,000 vectors):

| Search | All cores |
|---|---|
| Everything | 5.1 ms (16.0 ms on one core) |
| Any RAW file | 4.4 ms |
| One volume in ten and one year in three | 0.27 ms |
| Every filter at once | 0.06 ms |

With two cameras and two file types in place of one of each, every filter at once takes 0.14 ms,
for four times as many photos compared.

That is inside the 10 ms, but slower than sprint 7's 2.9 ms. The one-core figure, whose
arithmetic did not change, is slower by about as much (16.0 against 10.3 ms), so the machine
ran slower that day; how much of the rest is the filters' was not separated. The rows read
again after a write take 332 ms (was 185), partly because they now carry folder and camera;
no search waits for that. Reading every vector at start-up took 1.3 s (1.7 s the first time).

#### 8.4 Media pipeline

* **Decode.** Windows Imaging Component, through `IImageCodec` (`Media/Wic/WicImageCodec`).
  The engine opens the file itself, shared for read, write and delete, and hands WIC the
  handle, so reading a photo never blocks another program from changing it. Everything is
  converted to 24-bit BGR and scaled with the Fant filter; EXIF orientation is then applied,
  so every thumbnail is upright. Color profiles are not applied yet.
* **Codecs.** JPEG, PNG, TIFF and WebP are always there. HEIF/AVIF and camera RAW depend on
  Windows codec extensions; the engine asks WIC which decoders are installed at start-up and
  reports them in `GET /api/v1/system` (`decoders`). A file whose codec is missing is failed
  with that reason and picked up when the codec appears. HEIF and AVIF carry rotation in the
  container and the decoder applies it, so their EXIF orientation is ignored. RAW files use
  their embedded preview when it is large enough, otherwise a full decode.
  *Checked on real files (sprint 4):* 431 Panasonic RW2 files, including seven shot in
  portrait, come out upright and match their JPEG siblings; one Samsung HEIC decodes with
  its capture time, offset and camera. *Still unchecked:* a HEIC shot in portrait (so the
  "ignore EXIF orientation" rule), AVIF, and raw formats other than RW2.
* **Metadata.** Read through WIC's metadata query reader in the same decode, not a separate
  managed EXIF parser as first planned: one parser fewer to harden against hostile files,
  and it reads HEIF and RAW containers for free. Capture time is stored as the camera's
  wall-clock time, plus its offset from UTC when the file records one (`OffsetTimeOriginal`);
  the zone is never guessed. EXIF text fields are read as UTF-8 when the bytes are valid
  UTF-8 and as Latin-1 otherwise, never in the machine's code page, so a camera or lens name
  with accents reads the same on every machine. Wall-clock rather than UTC because of what real files showed: a
  Panasonic FZ1000 II writes the offset into its JPEGs but not its RW2 files, so converting
  only the files that have one put each RAW+JPEG pair eight hours apart.
* **Sizes.** `grid` (384 px long edge) and `preview` (1600 px), both JPEG at WIC's default
  quality. Images are never enlarged.
* **AOT interop.** WIC is COM; the engine calls it through CsWin32 with marshalling disabled,
  wrapped in a small safe API. Publishes under Native AOT with no warnings.
* **Cache.** `{data}/thumbs/{hash[0..2]}/{hash}_{size}.jpg`. Keyed by content hash, so
  duplicates and moved files share thumbnails and the path never needs storing. Written to a
  temporary name and renamed; an existing file is never replaced. Temporary files a crash
  left behind are removed at the next start once they are an hour old.
* **Serving.** `GET /api/v1/thumbs/{key}` where the key is `{32 hex digits}_{size}` exactly as
  the asset list hands it out; anything else is 404, and no other client input reaches the
  path. Responses are `immutable` with a one-year max-age and an `ETag`. If the catalog knows
  the content but the file is gone, the thumbnail is queued again and the answer is 503 with
  `Retry-After`, unless every copy of the photo is on a volume that is not connected: then
  nothing can make it, so the answer is 404 until the volume returns.
* **Reaching a browser.** The engine listens on loopback, so a browser on another device
  cannot load thumbnails from it, and a page loading pictures from another origin would be
  cross-origin. The web host therefore serves `GET /thumbs/{key}` on its own origin and
  fetches from the engine, passing through only the status, the body and the caching
  headers. `INeonSiftClient.GetThumbnailUrl` hides the difference: the web host answers with
  its own path, a client that can reach the engine directly (the Windows app, sprint 9)
  answers with the engine's address. The map's pictures go the same way, as `GET /map/tiles/{z}/{x}/{y}` and
  `GetMapTileUrls`, with the paired device's token when it is a device that asks; only three numbers that are a place
  on the map reach the engine's address (`MapTileAddress`), and 409 is passed on too. On Android `ThumbnailBridge` does both.
* A possible speed-up, not done: WIC's JPEG decoder can decode at 1/2, 1/4 or 1/8 scale
  (`IWICBitmapSourceTransform`), which would cut most of the 49 ms decode.

**The map's pictures** (`Map/`, v0.3, #233; decided in 11.12)

* **Off until the yes.** `MapConsent` is one file in the data folder, `map-turned-on.txt`, with the time,
  a name for what the person was told (`MapText.WhatIsSent`) and a hash of the address of the server it was about. No file,
  or another name or server in it, is no yes, so a
  new installation and an upgraded one start with the map off. `POST` and `DELETE /map` are for the
  owner at the computer, as the NPU's license is.
* **Turning it off** ends the requests under way, lets none that were waiting be sent, and deletes
  the kept tiles, since they show where the person looked. A `map-turned-on.txt` that cannot be
  deleted (read-only, or held open) is overruled by a second file, `map-turned-off.txt`; if that cannot be
  written either, the answer is 500 `not_saved`, with words for the person. Tiles that could not be
  deleted are deleted at the next start, whether or not anybody opens the map.
* **`MapTiles`** keeps a tile as one file under `map-tiles`: how long it is good, the server's `ETag`,
  the picture. It is good for as long as the answer says, or seven days; then the server is asked
  with `If-None-Match`. When the server does not answer, the old tile is used however old. At most
  500 MB is kept, and the tiles looked at longest ago, to the day, go first. Room is made beside the
  tiles and not before them: with 34,000 of them (500 MB) it took 0.7 s, and a new tile meanwhile
  a median of 0.5 ms, 95 in 100 within 10 ms (X2 Elite, a server played from memory, one run).
* **A disk that takes nothing** is a warning in the log, and the last 256 tiles are then held in
  memory, so that looking at a place again is not another request.
* **A client may keep a tile but not show it again without asking** (`no-cache`, with an `ETag` made
  from the picture), so the map turned off at the computer is off on every device at the next look.
* **What is asked for.** The address is OpenStreetMap's, fixed in the build, or the one the person
  chose. Redirects are not followed, and the request carries `NeonSift (+https://github.com/mikelor/NeonSift)`,
  so that whoever runs the server can write before they block, and, for an old tile, its `ETag`. At most two requests run at
  once. One nobody waits for any longer, because the map moved on, is not sent.
* **Another server** (#237) is kept in `map-server.txt`: the address, and the credit if one was given.
  Choosing it turns the map off and deletes the tiles of the one before, and the yes has to be given
  again, for that server. The address is HTTPS, or HTTP for a server on the computer itself; `{z}`, `{x}` and
  `{y}` go after the server's name, so every tile comes from the one that was agreed to. It may hold a
  key, so it is in that one file, in plain text, and in no log or trace; a paired device is told the
  server's name only, which is no help where the key is part of the name. The choice is written down
  before the map is turned off, so the yes to the server before stops counting even if its file cannot be deleted.
  With no credit given the map shows OpenStreetMap's: most such servers draw its data, and its license asks for it. The file changed by
  hand has no yes, since that names the address it was for.
* **When there is trouble** all tiles wait, not only the one: 10 seconds after no answer, a minute
  after a refusal or as long as `Retry-After` says, up to an hour. `GET /map` names the trouble. An
  answer that is neither a PNG nor a JPEG, such as a hotel's sign-in page, counts as a refusal and is not kept. A
  404 is about the one tile, which is not asked for again for an hour, and holds up no other.
  An answer that was already on its way when another request failed ends the wait, as the server is
  there; it does not end the wait after a refusal. Before, it took back the message and not the
  wait, which left gaps in the map and no word about them.
* **Which tile** was asked for is logged only at debug level, for the same reason the tiles are deleted. The web host,
  which passes tiles on, writes nothing of its requests to the engine for pictures (`AddressLogTests`).
* *Checked* in the native build behind a proxy that noted every attempt: none before the yes, none
  after it was taken back, and no host but `tile.openstreetmap.org`; and with a tile server on the
  same computer. With the owner's yes it was
  then turned on against OpenStreetMap's own server, in the Windows app, to make the documents' pictures (#267): the world
  and the Alps at two zooms came, and a second look came from the kept tiles.

#### 8.5 Persistence

`Microsoft.Data.Sqlite`, WAL mode, `synchronous = NORMAL`, hand-written SQL (no ORM, AOT-safe).
One writer connection fed by a channel; pooled read connections. Migrations are numbered SQL
scripts tracked with `PRAGMA user_version`.

```sql
CREATE TABLE Volumes (
    VolumeId       TEXT PRIMARY KEY,     -- GUID minted by NeonSift
    VolumeGuidPath TEXT,                 -- \\?\Volume{...}\ when available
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
    RelativePath    TEXT NOT NULL,       -- relative to volume root
    FileSizeBytes   INTEGER NOT NULL,
    FileModifiedUtc TEXT NOT NULL,       -- with size: cheap "unchanged?" check
    ContentHash     BLOB,                -- 16-byte XxHash128; NULL until hashed
    MediaType       TEXT NOT NULL,       -- jpeg, heif, raw:rw2, ...
    PipelineState   INTEGER NOT NULL,    -- 0 discovered, 1 hashed, 2 thumbnailed, 3 embedded, 100 failed
    FailureReason   TEXT,
    CapturedAt      TEXT,                -- camera wall-clock time
    CapturedAtOffsetMinutes INTEGER,     -- offset from UTC; NULL: the file records no time zone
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
CREATE INDEX IX_Assets_Browse     ON Assets (COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC);
CREATE INDEX IX_Assets_Hash       ON Assets (ContentHash);
CREATE INDEX IX_Assets_Pipeline   ON Assets (PipelineState) WHERE PipelineState < 3 OR PipelineState = 100;

CREATE TABLE Models (
    ModelId    INTEGER PRIMARY KEY,
    Name       TEXT NOT NULL,            -- e.g. "mobileclip-s2"
    Version    TEXT NOT NULL,
    Dimensions INTEGER NOT NULL,
    IsActive   INTEGER NOT NULL,
    FilesKey   TEXT,                     -- hash over the files that make the vectors (11.7)
    UNIQUE (Name, Version, FilesKey)
);

CREATE TABLE Embeddings (                -- keyed by content, shared across duplicates
    ContentHash BLOB NOT NULL,
    ModelId     INTEGER NOT NULL REFERENCES Models(ModelId),
    Vector      BLOB NOT NULL,           -- Dimensions x float16, L2-normalized
    PRIMARY KEY (ContentHash, ModelId)
) WITHOUT ROWID;

CREATE TABLE MarkedPhotos (              -- a photo in an album or under a tag (v0.2)
    PhotoId      INTEGER PRIMARY KEY,
    AssetId      INTEGER UNIQUE REFERENCES Assets(AssetId) ON DELETE SET NULL,
    VolumeId     TEXT NOT NULL REFERENCES Volumes(VolumeId),
    RelativePath TEXT NOT NULL,          -- last known place
    ContentHash  BLOB                    -- last known content
);
-- Albums, AlbumPhotos, Tags and PhotoTags refer to PhotoId, never to AssetId.
```

Why embeddings moved out of `Assets`: wide BLOBs in the hot table slow every browse query;
keying by content hash means duplicates and moved files are never re-embedded; and keying by
model lets a new model be indexed in the background while the old one keeps serving searches.

Volume identity is harder than it looks: file-system serials change on reformat and are only
32 bits on FAT/exFAT cards, and volume GUID paths are per-machine. Worse, a GUID path belongs
to the device slot, so two memory cards used in the same reader share one; it cannot be
trusted alone. Matching (`VolumeMatcher`) is therefore: GUID path **and** serial equal, the
same volume in the same place (a relabel is fine); else serial + label + size equal, the same
volume on another port or machine; else a new volume. When several known volumes fit (cloned
disks) the most recently seen wins until the UI can ask.

As built in sprint 3 (`Data/Migrations/001_initial.sql` holds `Volumes`, `Roots` and
`Assets`; `Models` and `Embeddings` come with the embedding stage):

* The database lives in `Engine:DataDirectory`, by default `%LOCALAPPDATA%\NeonSift`; the
  Aspire AppHost points development runs at `%LOCALAPPDATA%\NeonSift-Dev`. A database from a
  newer build is refused at startup and left untouched.
* `Microsoft.Data.Sqlite` 11.0.1 publishes under Native AOT for `win-arm64` with no trim or
  AOT warnings; `e_sqlite3.dll` (1.7 MB) ships beside the executable.
* Removing a root deletes the catalog rows only that root covered. Files are never touched.

Sprint 6 added `004_models_and_embeddings.sql`: the `Models` and `Embeddings` tables as
above. Vectors are stored as little-endian 16-bit floats (1.5 KB each at 768 dimensions) and
read back as 32-bit floats for the scan. When the model changes, the previous model's vectors
are kept, so going back costs nothing; they are not yet cleaned up. A failed embedding leaves
`PipelineState` at 2 with a `FailureReason` beginning `embed:`. Removing a root also deletes
the vectors only its photos had.

Sprint 5 added `003_browse_order_index.sql`: `IX_Assets_CapturedAt` is replaced by
`IX_Assets_Browse` on `(COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC)`, the order
the grid reads in.

Sprint 4 added `002_capture_time_offset.sql`: `CapturedAtUtc` became `CapturedAt` plus
`CapturedAtOffsetMinutes` (see 8.4). `Width` and `Height` are the size as displayed, after
rotation. `Volumes.LastSeenUtc` is written when a volume's details change or every ten
minutes while it stays mounted, not on every poll.

**How an album or a tag recognizes a photo** (v0.2, `006_albums_and_tags.sql`,
`MarkedPhotoStore`). An album holds a `MarkedPhoto`, which remembers where the photo was and
what it held, and points at the row in `Assets` while there is one. A trigger keeps the place
and content current when the scan moves or re-hashes the row, so no other code has to.

| What happens | What the album does |
|---|---|
| Moved or renamed on the same drive | Keeps it: the scan gives the row its new path |
| Edited in place | Keeps it, and remembers the new content |
| Its drive is away | Nothing changes; the row is still there |
| Its folder is removed and added again | Finds it again after the run, as below |
| Moved to another drive that is watched | Finds it by its content |
| Deleted, with an identical copy elsewhere | Shows the copy |
| Two identical copies, one added | Only that one is in the album |
| Deleted, or its folder not added again | Not shown, but remembered: it returns if the file does |

Finding again (`Reattach`) runs after a scan when a marked photo has lost its row or its file.
It looks in this order: the same place with the same content; the same content anywhere, the
same drive first; the same place with other content (edited meanwhile). The last waits until
nothing on that drive is still to be hashed, so a photo renamed while another took its old
name is not mistaken for it. "Content" is `ContentHash`, an `XxHash128` over the whole file:
not cryptographic, but two different photos sharing one by accident is not a practical risk. A row belongs to at most one marked photo. A marked photo in no
album and under no tag is dropped. Known limits: a photo both moved *and* edited while its
folder was not watched is not found, and another photo put at the same path, with the first
nowhere to be found, is taken to be the first one edited. Whether a drive still has files
to hash is asked once for the run, not once for each lost photo; 5.2 has what it costs with
20,000 photos lost at once (about a second).

**Filters over the whole library** (v0.2, `008_photo_filters.sql`, `PhotoFilterRules`,
`FilteredLists`). A filter is volumes, a folder with everything in it, cameras, file types
(any RAW is one of them) and first and last days. Several of one kind widen it: a photo need
match only one of them. Different kinds narrow it: each must hold. A folder is a path on a
volume, so it needs exactly one volume. A photo with no recorded date is left out while days
are chosen, in the grid as in a search.

* **One index for all of them.** With v0.1's indexes a filtered page took up to about 340 ms
  at 100,000 photos, because each photo's row had to be read to be judged. `IX_Assets_Filter`
  holds the browse order first and then every column a filter looks at, so SQLite walks it in
  the grid's order, judges each photo from the index alone and sorts nothing. An index for
  each filter would be quicker for that one, would need a sort, and would do little for
  two filters together.
* **The camera's name** is put together from make and model as the viewer shows it, by an
  expression that is in the index. A generated column was tried and dropped: SQLite will not
  open a blob for reading in a table that has one. The expression in the migration and in
  `AssetStore.CameraName` must stay the same word for word, and a test reads the query plan.
* **The matching photos are kept** as a list of ids for the last four filters, until the
  catalog is written to. The total is then known, and a page is a slice of that list,
  wherever it is.
* **Without a filter only the number of photos is kept** (v0.3.1, #286), until the catalog is written to. Nearly all
  the time of a page was counting them, 3 to 4 ms at 100,000, and walking to the page, up to 3 ms more at the end.
  With the count known, a page past the middle is read from the other end of the same index and turned around, so none
  walks past more than half. The first page after a write counts and reads in one transaction: the two must be of one moment, or a
  page read from the end would be another one.

A page of 100, X2 Elite, a made-up catalog of 100,000 photos, median in ms
(`measure-filters` in `NeonSift.Benchmarks`):

| Filter | First page after a change | Start, middle or end after that |
|---|---|---|
| A volume | 27.8 | 0.2 to 0.3 |
| A folder: the whole volume | 28.5 | 0.2 to 0.3 |
| A folder: one year | 24.7 | 0.2 to 0.3 |
| A camera | 22.7 | 0.2 to 0.3 |
| A file type | 24.5 | 0.2 to 0.3 |
| Any RAW | 25.5 | 0.2 to 0.3 |
| Eight years | 16.1 | 0.2 to 0.3 |
| A camera in one month | 0.2 | 0.2 to 0.3 |
| Every filter | 12.2 | 0.2 to 0.3 |

**The first page misses the 10 ms** of 5.2, for most filters. It is the walk through the index
that finds every match, which gives the total that the grid's scroll bar needs; without a
total the grid could not be built. It happens once for a filter and again after the catalog
has changed, and 12 to 28 ms is not a wait a person notices. While a scan is writing, the
kept lists are dropped at every write, so any page then costs what a first page does, not
0.2 ms; the grid asks again at most every two seconds. The cameras and file types to choose
from take 45 ms, asked for when the filters are opened, and the folders inside a folder 19 ms. Neither list has
a limit, by choice: a library has tens of cameras, and a folder left out could not be reached.

**Several choices cost no more.** Measured when they were added, with the machine on battery
and therefore about four times slower than the table: the version before and the version after,
one straight after the other, gave the same times for the same filters. Three cameras took
126 ms for a first page beside 108 ms for one, and two volumes with two file types 155 ms, for
more photos found. Every later page took about 1 ms.

**Photos by place** (v0.3, F2.4, `015_photo_places.sql`, `PhotoPlaces`, `PlaceGroups`,
`PlaceGroupLists`, #240). A filter can also hold an area of the world and a group of the map, so
the grid, an album, a search and the map go by the same two. Nothing is stored for it but an
index: groups are worked out when a map asks.

* **What is a real position** (`PhotoPlaces.Real`). A latitude from -90 to 90 and a longitude from
  -180 to 180, and not within 0.001 degrees (about 100 m) of 0, 0, which is what cameras and programs
  write for want of one; that point is open sea. Zero in one of the two alone is real: the
  equator, Greenwich. Anything else counts as no position, on the map and in the photo's
  details. The rule is applied to what the catalog holds, so an older catalog needs no new scan.
* **A pair** is one photo, at the position of the file that is shown, or else of the first file
  behind it (the lowest `AssetId`) that has one. Its details, a search and an album's cover say the same. The list of identical files
  is of files and not photos, and says only what each file has itself.
* **An area** includes its edges. West greater than east goes across the date line. The map's own
  north and south edges (85.05 degrees) reach to the poles, as photos beyond are drawn there.
* **Groups are made for the whole world at a zoom, not for a view.** Each photo falls in a cell of
  a grid that lies on the world, three cells to a tile unless asked otherwise. Cells are taken from the
  fullest to the emptiest; one whose photos are on average within 0.8 of a cell of a group next to it joins
  the nearest such group, and the group stays where it was. The world goes around sideways, so
  the date line is no edge. A view is a choice among those groups, with one cell more on each
  side, so a group cannot move, change its count or change its cover while the map is dragged.
  The trial grouped the view, and a group at its edge could change.
* **A group is named by its cells** (`48.17.22.18.22`: cells around the world, then columns and
  rows). Which photos are in it follows from that and their positions, so the engine remembers
  no group and the count is what opens, with any filter beside it. The rectangle around it is
  given too, for zooming in, and can hold some of a neighbor's photos.
* **The cover is the first photo in the order of the list behind the map**: the newest in the
  library, the best match in a search. It is known without reading anything more, it is the
  photo the group opens on, and zooming in keeps it in view: a cover is also the cover of
  whichever smaller group it falls in. A photo gets its position and its small picture in the same step, so a cover
  has one, except for a moment in a pair where only the RAW has been read.
* **A search** is shown by the hits the screen already has, up to 500. Asking the engine to search
  again within a group could find others, and the count would not be what opens. So each
  group of a search lists its hits.
* **No position** is counted among the photos that pass the filters, not in the whole library.
* **A view has at most 20,000 cells**, more than ten screens of 3840 by 2160; more is refused and not cut short.
* **An older engine** does not know `area` or `group` and answers with photos from everywhere. An
  answer that went by them says so (`byPlace`), and `NeonSiftHttpClient` throws
  `engine_too_old`, with a sentence for the person, when it does not.

Every position is kept in memory and read again when the catalog was written to, like the lists of
the filters. What the other filters let through is kept apart from the area, so moving an area
is no new pass over the index. Two lists of an area or a group are kept beside the four of the other filters, so that
opening group after group does not push out what other screens page through. The groups of
the last two maps are kept as well.

X2 Elite, **on battery**, a made-up catalog of 100,000 photos of which 87,507 have a position, most
around 60 places; median of 21 in ms, slowest in brackets (`measure-map` in `NeonSift.Benchmarks`):

| Filter | First view after a change | First at another zoom | Map dragged |
|---|---|---|---|
| None | 40.2 (69.7) | 4.9 (6.2) | 0.1 (0.6) |
| A volume | 54.9 (125.6) | 3.3 (5.6) | 0.2 (0.2) |
| A folder: one year | 52.3 (65.0) | 0.2 (0.5) | 0.1 (0.2) |
| A camera | 51.7 (69.6) | 2.5 (4.4) | 0.1 (1.9) |
| Any RAW | 64.8 (129.1) | 1.4 (2.7) | 0.1 (0.2) |
| Eight years | 39.5 (64.1) | 3.1 (4.6) | 0.2 (1.6) |
| An album of 20,000 | 52.8 (92.3) | 1.6 (2.8) | 0.1 (0.5) |
| A tag on 20,000 | 51.7 (68.6) | 0.9 (2.0) | 0.1 (0.6) |
| An area | 33.8 (44.8) | 4.3 (10.6) | 0.1 (0.1) |
| Every filter | 48.4 (76.6) | 0.1 (0.2) | 0.0 (0.0) |

* **A second run** on the same machine, also on battery, gave 39.9 to 53.3 ms for a first view by most filters,
  and 80.9 for the album and 71.8 for the tag. The differences are what the machine varies by; the reading that takes this time was the same.
* **A search in an area** first works out which photos are in it: 1.8 ms for an area with 69,117 photos and 1.6 for the
  whole world. That is all an area adds; the comparing itself was not measured with one.
* **While a scan writes**, about 80 times a second, every view is a first one: 37.3 ms with no
  filter and 49.6 ms with a camera.
* **Close zooms** have more groups to make: 9.1 ms at zoom 8 (9,965 groups in the world), 22.5 at 12,
  34.5 at 16, of which a view held at most 170 at any zoom tried.
* **The grid in an area or a group**: 32.5 to 60.6 ms for the first page after a change, 0.2 to 0.3 ms
  after that, like the other filters above.
* **The list in the strip that follows the map** (#256), asked for each time the map rests, always for an area not asked for
  before. X2 Elite, on battery, 100,000 made-up photos, in the engine without HTTP, the first 100 and the count:

  | In view | Photos | After a drag | After the catalog changed |
  |---|---|---|---|
  | The world | 85,449 | 1.1 (2.8) | 37.3 (62.0) |
  | Europe | 69,116 | 2.3 (2.9) | 40.1 (54.3) |
  | A town | 2 | 1.3 (1.8) | 31.8 (52.7) |
  | The world, a camera | 24,446 | 0.6 (3.0) | 56.5 (66.2) |
  | Europe, a camera | 19,797 | 1.1 (3.7) | 55.8 (72.4) |
  | A town, a camera | 2 | 0.6 (1.2) | 52.8 (111.2) |

  The area is looked up in the positions in memory, so only the first after a change reads an index, as the groups do. The quarter of a second the map has
  to rest (`MapFollowing.Rest`) is therefore not for the engine's sake, and stays: without it the strip would change its photos, and fetch
  their thumbnails, for every view on the way. The time until the strip is drawn was not measured. In the same run the
  groups' first view took 83 to 139 ms, about twice the table above; the machine was slower, and why was not looked into.
* **Native, over HTTP**, a similar catalog: the first view after a start 93 ms, a drag 1.1 ms, another zoom
  16.2 ms; all groups of a view opened exactly their count and their cover, with and without a camera. Opening a catalog
  of 100,000 photos from before migration 015 took 0.54 s with the start of the engine.
* **The first version took 120 to 172 ms.** Most of that was `SqliteDataReader` going over 100,000
  rows, so a pass over a whole index now steps SQLite's statement itself (`SqlExtensions.EachRow`),
  and the unfiltered list is read from the grid's index, which is smaller. Most of what is left is
  reading the filters' index from the file; having SQLite map the file into memory cut it to
  about a third in a trial, and was left out: a disk error would then end the engine where now it is an error
  that is handled.

**Identical files** (v0.2, F2.11, `009_identical_files.sql`, `AssetStore.ListDuplicates`,
`GET /duplicates`). Files are identical when their `ContentHash` and their size are the same;
nothing looser is listed.

* **What that claims, and what it does not.** `ContentHash` is `XxHash128` over every byte of
  the file (`XxHash128FileHasher` reads to the end; nothing is sampled). The files themselves
  are never compared, so "identical" means the same size and the same 128-bit hash. The hash
  is not cryptographic: two different files a person happens to own colliding is not a
  practical risk, but files built to collide could. So the screen, the guide and the release
  notes say what is compared and that it is not byte by byte (`DuplicatesText.Compared`), and
  none of them says "byte for byte". A hash is taken again only when the scan sees a file's
  size or modified time change (`Scanner`, then `AssetStore.Upsert` clears it): a file altered
  with both kept is listed by its old hash until one of them changes. The file is read with
  full sharing, so one being written while it is hashed gets the hash of what was read, which
  can be a mix of old and new bytes, and the right one at the next scan, when its modified
  time has moved.

* **What counts as a copy** (`AssetStore.CanBeCopy`): the file is there (`IsMissing = 0`), has
  been hashed, and is not empty. Every empty file has the same hash, and a photo of no bytes
  is a file that failed, not a copy of every other one that did. A file on a drive that is away
  counts and is marked (`AssetInfo.IsVolumeOnline`); one that has gone from its drive does not.
  A file that could not be read as a picture still counts: it is the bytes that are compared.
* **A page is groups, not files**, at most 200, ordered by the space the extra copies take
  (`(copies - 1) × size`), then by hash so that the order is the same each time. Each file
  carries its folder relative to the volume, the volume's label, and when it was last changed:
  identical files were taken at the same moment, so the date taken would not tell them apart.
  Every page also carries the totals for the whole catalog: groups, extra files, and their bytes.
* **Pages of one list** (`DuplicatePage.Revision`). Each request is its own snapshot, and pages
  are by offset, so a group that comes or goes between two requests moves every later group
  a place: the next page would repeat a group or step over one. Each page therefore says
  which list it is a page of. The revision is the three totals and the sum of the `AssetId`
  of every file in a group, read in the page's own snapshot: it changes when a file joins or
  leaves any group, which is the only way the groups or their order change, and not when a
  scan commits anything else. A revision of the whole catalog would change with every file a
  scan reads, and the list could not be paged while one runs. `DuplicateList` adds no page
  whose revision is not the first page's: it keeps what is listed, says the groups changed,
  and offers the list again from its start. Two changes whose sums cancel exactly would go
  unseen; nothing is deleted on the strength of the list. The page size is held to 1 to 200
  (`DuplicatePage.MaxGroups`) by the engine and by `DuplicateList` alike, since the list
  counts its place in what it asked for.
* **A paired device may not call it.** It is not in `TokenGate`'s list of what a device may
  call, so a device is refused with 403. What the list is for is getting to each file, which
  is done on the computer that holds them; phones and browsers have no such screen (F2.19).
* **`IX_Assets_Copies`** is a partial index on `(ContentHash, FileSizeBytes)` holding only the
  files that count, so finding the groups is one pass over it, already in the order they are
  grouped by. SQLite still reads each file's row (its plan says `USING INDEX`, not `COVERING
  INDEX`, as `IsMissing` is not in the index); the times below are with that. A test asks
  SQLite for the plan of the query `AssetStore` runs and fails if the index is not in it.
  Its `WHERE` must stay word for word what `CanBeCopy` says, or SQLite does not use it.

Measured 2026-12-30 on the X2 Elite (`measure-duplicates` in `NeonSift.Benchmarks`): 106,000
files of which 5,000 groups, median (slowest) of 15, in milliseconds:

| | without the index | with it |
|---|---|---|
| Count the groups | 477 (645) | 22 (24) |
| First 50 groups | 471 (659) | 17 (36) |
| 50 groups in the middle | 480 (820) | 16 (16) |
| 200 groups, the most a page holds | 467 (678) | 20 (26) |

A page asks for both the count and the groups, so about 40 ms, where it was about a second.
What the index costs a scan was not measured; it holds two columns of each file.

**What the index costs a scan**, in the same run on battery: 20 MB of a 65 MB catalog at
100,000 photos. Adding a photo's row takes the same time with it as without. Writing what was
read from the photo takes 0.15 to 0.18 ms, against 0.07 to 0.09 without, which is about 8 s
over 100,000 photos, spread through a scan that decodes every one of them.

**What albums change about the catalog.** Until v0.2 all of it could be made again from the
photos, and two choices rested on that:

* `synchronous = NORMAL` can lose the last writes in a power cut. A scan repairs that for
  photos and nothing would for an album, so what a person makes is written durably
  (`CatalogDatabase.WriteDurablyAsync`, #170): the one writer sets `synchronous = FULL` for
  that transaction and puts `NORMAL` back, so the commit is on the disk before the request is
  answered and a scan's writes stay as fast as they were. Every endpoint that changes an
  album goes through it, and those for tags will.

* Migrations take no copy of the catalog first. 006 and 007 do not need one: each is one
  transaction, and a v0.1 catalog holds nothing that cannot be made again. A later migration
  that touches albums or tags should make a copy.

**Albums in the engine** (v0.2, `AlbumStore`, `AlbumEndpoints`, #170). An album is a name and
marked photos. A photo is in an album once however often it is added. An album is one more
part of a `PhotoFilter` (`Album`), so its photos are the photo list: pages, identifiers for a
selection, months, the other filters with it. A search in an album reads which photos it
holds when it is asked (`ScanFilter.Only`), since that is not in the search index. Deleting
an album removes its rows and nothing else; a photo that was only in it stops being
remembered at the next `Reattach`. The screens are below (`AlbumsPage`, #171). An album's
name is found by a search (the index of names, below). Export is below (the file of albums
and tags).

* **Names** are unique whatever the case of their letters, and an album may be renamed to
  its own name written another way. The engine compares them itself, in normalization form
  C and without regard to case, because SQLite's `NOCASE` folds only the 26 English
  letters: to it "Été" and "été" are two names. The one writer makes the check and the
  write one step. Length is counted in UTF-16 units and characters that cannot be seen are
  allowed; both are noted in the code as shortcuts.
* **What an album shows** is what the photo list shows (`AlbumStore.Present`, used by the
  count, the cover, the list and search alike): photos that have a row in the catalog and
  whose file is there. One whose file was deleted, or whose folder was removed, is
  remembered and is back when the file is. Until then it cannot be taken out of the album,
  since the request names photos by an id it no longer has.
* **An id is never given twice** (`010_asset_ids_once.sql`). SQLite gives a new row the
  highest id plus one, so removing the newest photo and finding another would have handed
  the same id to a different photo, and a screen still holding the old id would have added
  the wrong one. `AssetIdMark` keeps the highest id ever given and `AssetStore.Upsert` takes
  the next from it. `AUTOINCREMENT` would do the same and needs the table rebuilt, with
  everything that refers to it.
* `GET /albums` answers with all of them at once. That is right for tens of albums and
  noted in the code as a shortcut.

Measured 2026-12-30 on the X2 Elite (`measure-albums` in `NeonSift.Benchmarks`), a made-up
catalog of 100,000 photos, 35 albums, one of 50,000 photos and most of 500; the middle of
several runs:

| | |
|---|---|
| Make an album, written durably | 0.5 ms (slowest 2.5); the same small write not durable, under 0.2 ms |
| Add 200 photos; the same 200 again | 11 ms; 3 ms |
| Add 5,000; add 50,000 (once each) | 78 ms; 0.76 s |
| List the 35 albums with counts and covers | 58 ms |
| One album of 50,000 with its count and cover | 32 ms |
| First page of an album of 200; of 50,000 | 21 ms; 58 ms |
| An album of 200 and one camera | 19 ms |
| Which photos an album of 50,000 holds, for a search | 13 ms |
| Take 100,000 ids out of the album of 50,000 | 0.37 s |
| Delete an album of 200 | 5 ms |

Counting what is missing reads a partial index of the missing photos alone
(`IX_Assets_Missing`), which is empty in a healthy library; before it, the list took 0.4 s.
The cover of a small album sorts its photos, and that of an album over 2,000 walks the
library from the newest until it meets one of them.

**Tags in the engine** (v0.2, `TagStore`, `TagEndpoints`, #172). A tag is a word of the
person's own on marked photos, as an album is a name on them, and so it survives what an
album survives. Differences from albums:

* **A tag exists while it is on a photo.** Putting a name on photos makes the tag if there
  is none of that name (`POST /tags/photos`); taking it off its last photo removes it, and
  so there is no empty tag to list or to clean up. `PUT /tags/{id}` renames it on every
  photo and `DELETE /tags/{id}` takes it off every photo; neither touches a photo or a file.
* **Names** are compared as album names are: form C, whatever the case, in any alphabet
  ("Θάλασσα" and "ΘΆΛΑΣΣΑ" are one tag). The folding is letter for letter, so "Straße" and
  "STRASSE" are two tags. At most 50 characters as .NET counts them (about 25 emoji), no
  line breaks or tabs, and something that shows: a name of zero-width characters alone is
  refused.
* **A tag's id is given once** (`012_tag_ids_once.sql`, `TagIdMark`). SQLite would give the
  next tag the id of the newest one that went, and a tag goes with its last photo; a filter
  left on or an address kept on a phone would then show another tag's photos. The highest
  id ever given is remembered, as for photos (010). Albums get the same
  (`013_album_ids_once.sql`, `AlbumIdMark`): an album made after the newest one was deleted
  does not get its id.
* **A filter** (`PhotoFilter.Tags`, `tag=` in the address, several at once): a photo with
  any one of them gets through, as with cameras. It counts toward the 100 choices a filter
  may hold, and it works in an album and in a search (`ScanFilter.Only`).
* A photo's own tags come with its details (`AssetDetail.Tags`); the tags of many photos at
  once, each with how many of them it is on, are `POST /tags/of`, for the Windows app's
  question about a selection.
* **Paired devices** may list the tags and filter by them (`GET /tags`, in `TokenGate`) and
  change nothing: every other tag route is the owner's (decision 11).

Measured 2026-12-31 on the X2 Elite (`measure-tags` in `NeonSift.Benchmarks`), a made-up
catalog of 100,000 photos with 503 tags, read from and written to the catalog directly (no
request, no JSON); writes wait for the disk:

| | |
|---|---|
| A new tag on 200 photos; 5,000; 50,000, none marked before | 7 ms; 74 ms; 0.74 s |
| The same 50,000 again, all with the tag already | 0.57 s |
| The list of 503 tags with their counts (one on 50,000) | 12 ms |
| The tags of one photo | 7 ms when one of them is on 50,000 photos: its count is read too |
| The tags of a selection of 200; of 50,000 | 0.7 ms; 127 ms |
| First page of the photos with a tag on 200; on 50,000 | 19 ms; 57 ms |
| A later page of them | 0.2 ms |
| Which photos a search with the tag on 50,000 may return | 45 ms |
| Rename the tag on 50,000; take it off 25,000; remove it from the rest | 10 ms; 42 ms; 21 ms |

The first page with a tag misses the 10 ms target for a page in section 5.2, as the first
page of most filters does, and for the same reason: the filtered library is listed once and
kept until the catalog is next written. A request names at most 50,000 photos, so the
slowest tag write is under a second.

**The file of albums and tags** (v0.2, `KeepStore`, `KeepEndpoints`, `KeepFile`, #174;
F2.14). Everything a person made, as one JSON file, so that it does not depend on
`catalog.db`. `GET /keep/export` gives the file's text and `POST /keep/import` takes it;
the Windows app (`KeepActions`, on the Albums screen) asks the person where, with Windows'
own pickers, and reads and writes the file itself. The engine is never given a path, and
writes nothing anywhere but the catalog.

* **The format** (`"format": "neonsift-albums-and-tags"`, `"version": 1`, indented, UTF-8
  without a byte order mark, names in their own letters):
  `volumes` (a number used inside the file, the drive's label, serial number, size, volume
  path and catalog id), `photos` (a number used inside the file, the drive's number, the
  path on that drive, the content hash as 32 hexadecimal digits or nothing when the file
  was never read), `albums` (name, when it was made, the numbers of its photos) and `tags`
  (name, the numbers of its photos). Only marked photos that are in an album or have a tag
  are written, with the place and content `MarkedPhotos` holds for them, so a photo whose
  folder was removed is written too. A newer `version` than the engine knows is refused; a
  later version that only adds fields keeps the number.
* **Which drive.** A catalog gives a drive an id of its own (`Guid.NewGuid()`), so a new
  catalog knows the same drive by another. A drive of the file is the catalog's drive with
  the same id; else the one with the same volume path; else the only one with the same
  serial number and label (and size, where both have one). A drive that matches none is
  not known.
* **Which photo**, by the rules of `MarkedPhotoStore.Reattach`, in three passes
  (`KeepStore.Finder.Place`), each finished for every photo of the file before the next
  begins, and an asset given to one photo of the file at most. First the asset in the same
  place with the same content, or in the same place at all when the file has no hash for
  it; for a file changed and not hashed again yet, the content is what its marked photo
  last knew. Then an asset with the same content anywhere, the same drive first. Then the
  asset in the same place with other content: when it is marked already, which is the
  catalog having followed the photo through an edit, or once nothing on that drive waits
  to be hashed. The passes matter for copies: of two identical files, the one still in its
  place is taken in the first pass and cannot be given to the one that was moved; and a
  photo that was renamed is found by its content before the file that now has its name is
  considered. (The first version placed photos one at a time, and both went wrong; two
  reviews found it.) Not settled by this: while a drive still has files to hash, a photo
  renamed with a marked photo now under its name, and its own content not hashed yet,
  is taken for that marked photo. A photo that is none of these and
  whose drive is known becomes a marked photo with no asset, which the next scan finds as
  it finds any marked photo whose folder was removed. One on a drive that is not known
  cannot wait (`MarkedPhotos.VolumeId` is a drive of the catalog): it is counted and named,
  and reading the file in again after its folder is added finds it.
* **What is changed.** Albums and tags are found by name with the engine's own comparison,
  and made when there is none, an album with the time the file gives. Memberships are added
  and none is taken away; nothing is renamed or deleted. So a second read of the same file
  adds nothing (waiting marks are found again by drive, path and hash), and a file from
  last month does not undo this month's work. A tag none of whose photos could be placed is
  not made, since a tag exists while it is on a photo. It is one transaction: a file with
  anything wrong in it (`KeepStore.Problem`) changes nothing and is refused with 400
  `invalid_file` and a sentence for the person.
* **The answer** (`KeepImportResult`) counts albums and tags made and already there (one
  named twice in a file once), the photos of the file found, waiting and left out, which
  add up to all of them, and names up to 200 of each of the last two by drive
  label and path. The app shows it (`KeepText.Result`).
* **Limits.** 200,000 photos, 10,000 albums and as many tags in a file, and 64 MB of text;
  more is refused before anything is read in. The same is asked before a file is given
  out (`KeepStore.TooMuch`, and the size of the text): a catalog with more gets 409
  `too_much` and no file, since a backup that cannot be read back is worse than none. A
  library that large needs a larger limit or a file in parts; neither is built.
* **One moment.** `KeepStore.Export` reads in one deferred read transaction, so a photo
  put in an album while the file is gathered is in all of the file or in none of it.
  There is no test for a write in the middle of it: the catalog offers no place to
  stop an export halfway, and a test by timing would pass by luck.
* **Who may.** The owner's app on the engine's machine only (`SystemEndpoints.AtTheComputer`:
  the owner's token, a loopback address, and no `Origin` or `Sec-Fetch-Site` header, as for
  the firewall rule). The routes are not in `TokenGate.DeviceMay`. The file names every
  marked photo's folder and file, which a paired device is otherwise shown only photo by
  photo, and reading one in changes albums and tags, which a paired device may not
  (decision 11).
* **A watched folder.** The save picker starts in Documents. When the place chosen is in a
  watched folder (`KeepText.WatchedFolder`), the app asks before it writes, and removes the
  empty file the picker made when the answer is no, told by its having been made after the
  picker was shown (`KeepText.MadeByThePicker`); an empty file that was there before is
  the person's and stays (principle: no writes into photo
  folders unless asked). The scanner takes no `.json` file for a photo.

Measured 2026-12-31 on the X2 Elite (`measure-keep` in `NeonSift.Benchmarks`), a made-up
catalog of 100,000 photos with 50 albums of 400 and 501 tags (one on 50,000), 62,985
photos in them, read from and written to the catalog directly (no request); writes wait
for the disk:

| | |
|---|---|
| Gather what the file holds | 0.11 s |
| Write it as JSON (9.2 MB before indenting) | 32 ms |
| Read the JSON and check it | 60 to 76 ms |
| Read it in, everything already there | 1.3 to 1.5 s |
| Read it in, every album and tag gone (120,000 memberships put back) | 1.4 to 1.7 s |
| Read it in, no photo of it in the catalog (62,985 wait) | 0.84 to 0.93 s |
| The same again | 0.53 to 0.60 s |

Reading in holds the catalog's one writer for that time, so a scan waits for it. The first
measurement did not finish in ten minutes: whether a drive still had files to hash was
asked for every photo, by a scan of every asset, and each waiting photo was looked for
among all that wait. Both are now read once (`KeepStore.Finder`).

**RAW+JPEG pairs** (v0.2, F2.2, `014_raw_jpeg_pairs.sql`, `PairStore`, #175). A camera set
to RAW+JPEG writes two files for one press of the button. The catalog keeps a row for each,
as before, and `Assets.PairedWith` on the RAW's row names the row of the file that is shown
in its place. A row with `PairedWith` set is *behind* another: it is in no list, no count and
no search result, and the photo it is behind answers for it.

The rule, which `PairStore.Refresh` applies to the whole catalog in one transaction:

* **A pair is a name.** The same drive, the same folder, and the same file name up to its
  last dot, letters compared without regard to case. `IMG_0001.JPG` and `img_0001.cr2` are a
  pair. The files' contents, dates and cameras are not looked at.
* **The shown file is a JPEG, or a HEIF when there is no JPEG.** With both, the JPEG is shown
  and the HEIF stays a photo of its own. With two JPEGs of one name (`.jpg` and `.jpeg`), the
  one the catalog has known longest. PNG, TIFF and WebP are never a pair's shown file: they
  are somebody's later work more often than the camera's.
* **Every RAW of that name goes behind it**, whatever its format: the camera's `.CR3` and a
  converted `.DNG` are both behind the one JPEG. Two RAW files with no JPEG are two photos.
* **`IMG.JPG` beside `IMG.RW2.jpg`**: the second is named `IMG.RW2`, so it is a photo of its
  own and `IMG.RW2` goes behind `IMG.JPG`.
* **A pair split over two folders is not a pair.** `raw\IMG.CR2` and `jpeg\IMG.JPG` are two
  photos. Guessing across folders would join strangers: cameras reuse `IMG_0001`.
* **A shown file must be there and readable.** A JPEG whose file is gone, or which failed to
  be read, hides nothing: its RAW is a photo again, with its own thumbnail from the preview
  the camera stored in it. When the JPEG comes back the RAW goes behind it again.
* **A RAW whose file is gone stays behind its JPEG**, and the photo's details say that file
  is missing (`PairedFile.IsMissing`). It is not listed as a missing photo of its own.

`Refresh` runs when the engine starts (so a catalog from before migration 014 has its pairs
without a scan), after each folder has been walked (a RAW goes behind its JPEG as soon as
both names are known, before either is read) and after every file of a scan has been read
(a file that failed or was lost hides nothing). It reads every JPEG, HEIF and RAW row and
writes only the rows that differ, so nothing is trusted from the last time: a row put behind
another by anything else is set free. `PairedWith` refers to `Assets` with `ON DELETE SET
NULL`: when a JPEG's row is deleted its RAW is a photo again at once. A failure at start is
logged and the next scan tries again. The pass looks at its cancellation token every
thousand rows it writes, so an engine that is closing does not wait for a first pass over a
large catalog; a pass given up leaves nothing behind.

**What treats a pair as one photo:**

| | |
|---|---|
| The grid and its count | `AssetStore.List`, `ListIds`, `CountAll`, and every filtered list, begin `WHERE PairedWith IS NULL`. `IX_Assets_Browse` and `IX_Assets_Filter` became partial indexes with that same condition, so a page is still read from the index in order and the count is the index's size |
| The status | `Assets`, `Browsable` and `Searchable` count photos. `Missing`, `Pending` and `Failed` still count files: the RAW behind a JPEG is hashed, given thumbnails and embedded like any file, so that it is ready the moment it is a photo of its own |
| A filter on the kind of file | finds a pair by either file: `raw:cr3` and **any RAW** find the JPEG with a RAW behind it, `jpeg` finds it too. The kinds to choose from include a kind that is only ever behind a JPEG |
| Search by description | the index holds shown photos only (`SearchIndex`), so no pair is returned twice. With a filter on a RAW kind, `PairStore.ShownWithKind` adds the photos with such a file behind them to what a scan may return |
| Search by name | `PhotoNames` still holds every file. A hit on a file behind another is returned as its photo (`PairStore.ShownFor`), once: `IMG_0001.CR2` finds the pair |
| A watched folder's count | `RootInfo.Photos` (`AssetStore.CountUnder`) counts photos as the grid does, read from `IX_Assets_Filter` |
| Albums and tags | hold **every file of the pair**, and count it once. `AlbumStore.Add` and `TagStore.Add` put the files behind a photo with it, `Remove` takes them out with it, and neither counts them. So when the JPEG is deleted, the RAW that takes its place is still in the album. `PairStore.Share` keeps it so however a file got there: every time pairs are looked for, after a lost photo is found again (`MarkedPhotoStore.Reattach`) and after a file of albums and tags is read in, each file of a pair is given the albums and tags of the others, in a few statements over all pairs. A pair nobody put anywhere gets no row in `MarkedPhotos` |
| Find similar | asked of a file that is behind another, the search compares with the photo it is behind (`PairStore.ShownOf`): the index holds no vector for the hidden file |
| The file of albums and tags | lists both files of a pair (8.5, `KeepStore`): it is a list of files |
| Identical files | unchanged: that screen is about files, and lists a RAW behind a JPEG if it has a copy |
| A photo's details | `AssetInfo.Paired` lists the files behind it (`PairedFile`: id, name, kind, size, missing), in lists, batches, search hits and the single photo. Absent when there are none |

A file behind another still answers when asked for by its id (details, thumbnail, original),
so the screens of #176 can show and reveal it. A stretch of a selection that begins or ends
at such an id says so in `NotListed`.

**A pair that is split without a deletion is two photos everywhere, also in its albums.**
Move `IMG.JPG` to another folder and leave `IMG.CR2`: the next scan frees the RAW, and an
album the pair was in lists both files, where it listed one photo; each of its tags counts
one more. This is decided, not overlooked. The other choice, taking the RAW out when it is
freed, cannot tell a JPEG that was moved from one that was deleted until the scan has read
every file, and would take out of an album the only file left of a photo whenever it guessed
wrong; and a RAW that a person added by itself before its JPEG arrived is not told apart
from one that was only ever behind. Listing a photo twice is seen and undone with one
**Remove from album**; losing it from an album is not seen. The user guide says so.

**Measured** with `measure-pairs` (`PairTimes`), a made-up catalog of 100,000 photos, then
the same with a RAW beside each of its 50,117 JPEGs (150,117 files); Snapdragon X2 Elite on
mains, the catalog read directly, milliseconds, median (slowest) of 15:

| | 100,000 files, no pairs | 150,117 files, 50,117 pairs |
|---|---|---|
| A page of 100 with the count: start, middle, end | 4.8 (7.0), 6.8 (7.2), 8.9 (10.3) | 5.8 (8.4), 8.5 (10.7), 10.9 (11.7) |
| Filter on JPEG, first page | 27 (32) | 34 (68) |
| Filter on any RAW, first page | 24 (27) | 52 (55) |
| Filter on one camera, first page | 22 (25) | 28 (32) |
| A later page of a filter | 0.2 (1.7) | 0.2 (0.2) |
| Cameras and kinds to choose from | 43 (48) | 59 (68) |
| `Refresh`, nothing to change | 106 (132) | 163 (189) |

The grid's target of 5.2 (a page in under 10 ms anywhere) is **met at the start and the
middle and missed by a millisecond at the end**, with or without pairs: this figure reads
the page and the count in one go on a machine doing other work, where sprint 12 measured
2.6 to 2.9 ms; pairs add 1 to 2 ms, for the larger table. **Met everywhere since v0.3.1**
(#286, above): 0.2, 3.1 and 0.2 ms with pairs. The first page of a filter was
already over 10 ms (above); a RAW filter is the one pairs make clearly slower, since it now
also asks which photos have a RAW behind them.

With the pairs in place: the files behind a page of 100 photos 0.1 ms, behind 5,000 photos
9 ms; which photos have a RAW behind them 6 ms; which photo each hidden file is 7 ms; the
status's counts 42 ms; the photo count of a watched folder of 50,000 photos 27 ms (it was
244 ms read from the table, before it was read from the filters' index). Once each: finding
the 50,117 pairs for the first time **4.9 s** (one transaction, which a scan's writes wait
for and which can be given up; it happens once per catalog, and during a first scan folder
by folder); adding 50,000 photos to an album with their RAW files 1.0 s, tagging them
0.85 s, taking them out 0.22 s (the files behind more than 500 photos are read in one pass,
`PairStore.BehindOf`; asked one photo at a time these were 1.2 s, 1.0 s and 0.35 s); the
albums with their counts 53 ms and the tags 22 ms; the first page of that album 75 ms and of
that tag 82 ms. With those 50,000 pairs in an album and under a tag, looking for pairs with
nothing to change takes 369 ms (median, slowest 386), of which 206 ms is the sharing of
albums and tags: it is paid after every scan, in the writer. Deleting the 75,008 files of
one drive took 5.6 to 6.0 s, against 4.3 s on the catalog before migration 014 (which had no
album or tag on them): each deleted row now also asks which rows were behind it. Opening a
catalog of 75,109 files with migration 014 took 0.6 s.

**On the screens** (#176; `PhotoText.Pair`, `PairExplanation` and `Files`, in
`NeonSift.Presentation` and tested there). A pair's tile carries the words **RAW+JPEG**
(**RAW+HEIF** when that is what is shown), bottom right, beside any mark of what is wrong
with it and not in its place; the tile's tooltip names the files (`PhotoText.Tip`; in a
browser it is the tile's own `title`, since the words on the picture take no pointer), and a
screen reader hears "RAW and JPEG" in the photo's name. In the stylesheet the words are
`ns-both`: `ns-pair` is the page a browser pairs on. The details say "RAW+JPEG, 2 files" as the format and list
the files, the shown one first, each with its kind and size and "file missing" when it is;
the single file size among the facts is left out for a pair, since each file says its own.
This is in the Windows app (`PhotoCell`, `PhotoView`) and on phones and in browsers
(`PhotoRow`, `SearchResults`, `PhotoViewer`). In the Windows app each file has its own
**Show in Explorer**, which takes the place of the one button a single file has; the file's
path is put together in the app from the engine's answer for that file's own id
(`PhotoFiles.RevealAsync(long)`), as it is for any photo, and no path goes to the engine.
**Open** and **Copy** are of the file that is shown. Adding a pair to an album or tagging it
needed nothing on the screens: the engine puts both files there. **A setting to show the
files apart was not built**: trying it showed no need that the details do not meet.

**Not done, and not tried:** a pair across folders; a pair found by the
files' contents; a real camera's files (the tests use files named as RAW that hold no
picture, and JPEGs made by the tests); a library on a network share.

**The index of names** (v0.2, `011_name_index.sql`, `NameStore`, #164, #165, #173; F2.1).
Two FTS5 tables with the trigram tokenizer and `remove_diacritics 1`: `PhotoNames` holds
each photo's path, camera and lens under its `AssetId`, and `LabelNames` holds the names of
tags (row `TagId * 2`) and albums (row `AlbumId * 2 + 1`). Triggers on `Assets`, `Tags` and
`Albums` keep them in step, so the scanner, a repair by hand and a test all index what they
write; a photo's row is indexed again only when one of its names changed.

* **What is found.** Each word of three characters or more has to be in the name, anywhere
  in it, in any order, whatever the case and with or without accents. Shorter words are
  not looked for: the index is of every three characters in a row. Each word is put in
  quotation marks before the index sees it (`NameStore.Query`), so nothing typed is read as
  the index's own query language. An accented letter is asked for both as one character and
  as a letter and a mark, since files copied from a Mac carry the second form.
* **How it is merged with the pictures** (`SearchService.ByName`). First, what is called
  exactly what was typed: the photos of a tag or an album of that name (the answer names
  them in `SearchResponse.Names`) and a file of that name with or without its extension,
  newest first. A file of that name is asked for apart (`NameStore.Exactly`), so it is first
  even when thousands of newer photos hold the word. Then the rest by reciprocal rank fusion (k = 60) of two lists: the photos a
  name found (those under a tag or in an album whose name holds the words, then those whose
  path, camera or lens does, each newest first) and the photos the model found. The two
  kinds of score do not compare, so only a photo's place in each list counts, and one that
  is in both rises. `SearchHit.ByName` says which hits a name found; one found by name
  alone has a score of 0. The lowest score asked for does not apply to them.
* **Not by the index's own rank.** Every match holds the words, so `bm25` says little more
  than which name is shortest, and working it out reads every match. Matches are taken
  newest first, at most 2,000 of them when nothing narrows the library. Within filters
  every match is read, since the few the filters let through could all be among those left
  out. Every tag and album whose name holds the words is taken, with no limit, for the same
  reason.
* **With no model** a search by words is answered from names alone, with
  `SearchResponse.NotDescribed` saying why the pictures were not searched; when no name
  matches either, the refusal is the one there was before (503). A fault in the index is
  logged and the answer is the pictures' alone.
* **A photo whose file is missing** is still in the library, shown as missing, and so it is
  still found by its name.
* Control characters in what was typed count as spaces: the index reads a query up to the
  first NUL.
* Shortcuts, noted in the code: the 2,000 is of the photos added last, not the best 2,000;
  `GET /tags` and the label search answer with everything at once.

Measured 2026-12-30 and 31 on the X2 Elite (`measure-names` in `NeonSift.Benchmarks`), a
made-up catalog of 100,000 photos whose paths are about 55 characters, read from the catalog
directly (no request, no JSON, no model). The first rows are the index alone
(`NameStore`); the last are all a search by words does for names (`SearchService.ByName`:
the index, the tags and albums, each found photo's place in the filtered library, and the
rows of the 120 photos answered):

| | |
|---|---|
| The index, of a catalog of 133 MB | 52 MB, and 8 MB for its copy of the names |
| Building it for a library already there (the migration) | 1.9 s |
| 10,000 rows written again with no name changed; with their folder changed | 0.37 s; 0.74 s, so about 37 µs a photo |
| A file's name, or part of it (1 to 100 photos found) | 6 ms (95th: 7) |
| A word in thousands of names, the newest 2,000 | 1 to 4 ms (95th: 5) |
| Two words, each in thousands of names | 14 ms (95th: 15) |
| Four words that are each in every name | 7 ms (95th: 7) |
| The same within filters, every match read: one word in every name; four | 48 ms (95th: 53); 130 ms (95th: 141) |
| Words in no name | under 0.1 ms |
| A tag's or an album's name, among 200 tags | 0.1 ms |
| **The whole search by name**, no filter: a file's name; a word in thousands of names; two such words | 13 ms (95th: 15); 3 to 8 ms (95th: 9); 16 ms (95th: 17) |
| The same while a scan is writing (the library is listed again for each search) | 29 to 42 ms (95th: 46) |
| Within one filter (a camera): a file's name; one word in every name; four such words | 13 ms; 58 ms (95th: 70); 143 ms (95th: 149) |
| Within one filter while a scan is writing: the same three | 36 ms; 82 ms; 167 ms (95th: 172) |
| A tag's name that is on 2,900 photos, any of the four | 2 to 28 ms |

The index is the largest thing in the catalog after the embeddings: 0.5 KB a photo. Most of
it is folder names said again for every photo in the folder. Indexing each folder once and
the file names apart would shrink it, at the price of a search in two steps; that is not
done. Four words that are each in every name, searched within a filter, is the one case
that goes over the target for an end-to-end text search in section 5.2 (95th percentile
under 100 ms), before the model's own time is added; it takes words like the name of the
folder everything is in. While a scan is writing, every search by name pays about 27 ms to
list the library again (`FilteredLists` keeps a list until the next write).

**An upgrade is tested** from a catalog at version 10 with photos, tags and an album
(`CatalogDatabaseTests`): each is found by its name afterward, and a script that fails part
way leaves the catalog at version 10 with no index, since `Migrator` runs a script and its
version number in one transaction.

`007_model_files.sql` adds `Models.FilesKey` and `ModelFiles`, the hash of each model file with
its size and time, so a file is read in full once and not at every start. It rebuilds `Models`,
which `Embeddings` refers to; such a migration begins with `-- foreign-keys: off`, and
`Migrator` then checks every reference before it commits and refuses if one is broken. It
checks before the script as well: a catalog that was already damaged is left as it was, and the
error names the rows and says how to start with a new one. On a
made-up catalog of 100,000 photos with their embeddings, both migrations together took under
0.1 s (Snapdragon X2 Elite).

#### 8.6 Contracts

`NeonSift.Contracts` has no dependencies and is fully source-generated for JSON.

```csharp
namespace NeonSift.Contracts;

// C# 15 closed hierarchy: switch expressions are exhaustive, and the explicit
// discriminator names keep the wire format independent of C# type names.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Idle), "idle")]
[JsonDerivedType(typeof(Scanning), "scanning")]
[JsonDerivedType(typeof(Processing), "processing")]
[JsonDerivedType(typeof(Paused), "paused")]
[JsonDerivedType(typeof(Faulted), "faulted")]
public closed record IngestionStatus;

public sealed record Idle(long Assets, long Browsable, long Searchable) : IngestionStatus;
public sealed record Scanning(string VolumeLabel, int FilesDiscovered) : IngestionStatus;
public sealed record Processing(int Hashed, int Thumbnailed, int Embedded, int Remaining,
                                double AssetsPerSecond, string Backend,
                                string? EmbeddingHeldBack = null)   // "on battery", "heat"
    : IngestionStatus;
public sealed record Paused(string Reason) : IngestionStatus;      // "battery saver", "heat"
public sealed record Faulted(string Stage, string Reason) : IngestionStatus;

public sealed record SearchRequest(
    string? Text = null,                 // exactly one of Text / SimilarToAssetId
    long? SimilarToAssetId = null,
    int TopK = 60,
    float? MinScore = null,              // null = the active model's default
    Guid? VolumeId = null,
    DateOnly? CapturedFrom = null,
    DateOnly? CapturedTo = null);

// A hit is the photo exactly as the grid lists it, so the UI draws a search result and a
// catalog page with the same code, plus how close it came.
public sealed record SearchHit(AssetInfo Asset, float Score);

public sealed record SearchResponse(IReadOnlyList<SearchHit> Hits, long Searched,
                                    double ElapsedMs, string Model);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SearchRequest))]
[JsonSerializable(typeof(SearchResponse))]
public partial class NeonSiftJsonContext : JsonSerializerContext;
```

Why not a C# 15 union: spike #24 (`spikes/UnionJson`) showed the source generator serializes
unions with no discriminator, and cannot tell apart cases that are all JSON objects. The
built-in structural classifier refuses this set outright because `Faulted` recognizes every
property of `Paused`. A closed record with explicit discriminators round-trips under Native
AOT as `{"kind":"paused","reason":"heat"}` and still gives the UI an exhaustive `switch`.

Sprint 8 added two optional fields, both absent from older engines and ignored by older
clients: `SystemInfo.BackendNote` (why a backend that was preferred is not the one in use)
and `Processing.EmbeddingHeldBack` (why embedding is running slower than it could).

**Browse paging (sprint 5).** The grid needs "rows 4,000 to 4,020" when the scroll bar is
dragged, so paging is by position (`skip`/`take`, at most 500), not by cursor. The order is
capture time, falling back to when the file was first seen, then the asset id, and
`IX_Assets_Browse` indexes exactly that expression, so a page costs a walk along the index
and never a sort (see 5.2). The price of paging by position is that a page can shift while a
scan is adding photos; the grid reloads what is on screen when the engine reports new
content, at most every two seconds, and keeps its scroll position.

**Filters (v0.2).** `PhotoFilter` is the one description of a filter, for browsing and for a
search:

```csharp
public sealed record PhotoFilter(IReadOnlyList<Guid>? Volumes = null, string? Folder = null,
                                 IReadOnlyList<string>? Cameras = null, IReadOnlyList<string>? FileTypes = null,
                                 DateOnly? CapturedFrom = null, DateOnly? CapturedTo = null);
```

* `GET /assets` takes it as query parameters, `volumeId`, `camera` and `fileType` repeated for
  each choice, and answers with the filtered total;
  `GET /assets/filters` lists the cameras and file types there are; and
  `GET /assets/folders?volumeId=&folder=` the folders directly inside one. The last two are
  new to paired devices: they tell a device nothing that the photos it may already list do not
  (`TokenGate.DeviceMay`).
* `SearchRequest.Filter` carries it for a search. The request's own `VolumeId`,
  `CapturedFrom` and `CapturedTo` still work for a client from v0.1, and are not read when
  `Filter` is given.
* A filter that cannot be used (a folder without exactly one volume, days in the wrong order,
  more than 100 choices of a kind) is refused as `invalid_filter`, with the reason in words.
* A folder's path can be long, and in an address each letter outside English takes six or nine
  characters. Both hosts accept a request line of 32 KB; Kestrel's own limit is 8 KB.
* **A v0.2 client with a v0.1 engine:** that engine does not know the filters and answers as
  if none were chosen. A phone is the case that can happen. It cannot get the choices from such
  an engine (404, or 403 for a paired device), so *Filters* then offers none and says that the
  computer has to be updated first. A bookmark with a filter in it still shows every photo.

### 9. Clients

The menu is Photos and Settings, with Folders, Devices, Engine and About in a second row under
Settings. Albums joins it later in v0.2, Map and People in v0.3 and v0.5; eight entries in
one row would not fit a phone.

* **`NeonSift.UI`** — all pages and components. Virtualized justified grid; search-as-you-type
  with debounce and cancellation of superseded requests; filter chips; inspector with EXIF
  and "find similar"; status bar driven by the SSE stream; a clear "offline volume" treatment.
* **`NeonSift.Windows`** (11.14) — the Windows app: its own screens in WinUI 3, compiled
  ahead of time, plus the engine supervisor. Folder picker, folder tree, drive-arrival
  notifications, "Show in Explorer", open, copy and drag out. In v0.1 the Windows app was
  `NeonSift.Maui` with a `BlazorWebView`; that left with the switch, and what is written
  below as built in sprint 9 is the record of it.
* **`NeonSift.Maui` on Android** (iOS after v0.1) — the same UI as a companion. Pairs by scanning the QR
  shown on the desktop. In v0.1 it is a remote client only. As built in sprint 11: one
  project with two targets; what differs is under `Platforms/` (on Windows the engine
  supervisor and the desktop shell, on Android the paired connection). The phone's root is
  `RemoteGate` in `NeonSift.UI`, which shows the library only while the paired computer
  answers and is tested there; the connection itself (`RemoteConnection` in
  `NeonSift.Client`) is tested against a real engine over its real listener. Android 8.0
  and later. Run on the reference phone (Android 17) against an engine on the X2 Elite
  over Wi-Fi: paired by link, 360 photos browsed, a described search answered in 7 ms
  once the model was warm (678 ms for the first), removal and a stopped engine both
  shown. Back closes an open photo (a history entry while it is open, which also
  makes a browser's back button do the same). The page keeps inside the system bars.
  What shows behind those bars follows the screen: Night under the pairing and waiting
  screens, the app's gray under the photographs (`RemoteConnection.ShowsLibrary`).
* **`NeonSift.Web`** — Blazor Server for LAN browsers. Reaches the engine over loopback and
  proxies thumbnails. Since sprint 10 it is also where a browser on another device pairs
  (section 6.3), and the **Devices** screen (in `NeonSift.UI`, shown only at the engine's
  machine) is where the owner shows a code and removes devices.

As built for v0.2 (filters and the search header):

* **The search stays.** The box and the filters in use stick to the top of Photos while the
  photos scroll. On a phone the menu scrolls away and leaves them the room: one line for the
  box, *Filters* and *Clear*, and one for the filters in use, which is swiped sideways when
  they are many. The page is told how much of the window the header covers (`keepClearOf`), so
  a photo reached with the arrow keys is never under it.
* **Filters need no search and no model.** *Filters* opens the choices: first and last day,
  volumes (with more than one), folder, cameras, file types. Folders are walked a level at a
  time. Each filter in use is a button that removes it; *Show all photos* clears everything.
  Either leaves the keyboard on *Filters*, since the button that was pressed is gone.
* **Volumes, cameras and file types are lists of checkboxes** (`ChoiceList`), and each choice
  has a button of its own among the filters in use. The list stays open while several are
  ticked. It is a popover of the browser's own, which closes it on Escape or a press outside.
  Choosing a second volume lets go of the folder.
  When nothing matches, the screen says so and offers to clear the filters.
* **The address holds the search** (`SearchAddress`): `/?q=`, `like=`, `volume=`, `folder=`,
  `camera=`, `type=`, `from=`, `to=`, with `volume=`, `camera=` and `type=` repeated for several.
  What the engine would refuse is left out when an address is read. Back and Forward move
  between searches, and Back closes
  an open photo first. One stretch of typing is one step, not one for each letter; Enter, or
  leaving the box, ends the stretch. *Find similar photos* takes the open photo's step, so
  Back returns to where the photo was opened. `like=` is an `AssetId`: after its folder is
  removed and added again such a bookmark finds nothing, or in the worst case another photo.
* **A request's first line may be 32 KB**, not the server's usual 8, since several cameras and
  a folder make a long address. This is wanted on the LAN listener too, where the line is read
  before the token is checked: a paired phone filters as well. The most a filter allows of
  everything at once can still be longer, and is answered with 414.
* **No log holds what was searched for.** The engine and the web host do not log a request's
  address, by a rule in `AddServiceDefaults` and not only in `appsettings.json`, which is not
  read when a host is started from another folder. A test for each holds it to that. In a
  browser, the address is in the browser's own history; the user guide says so.
* **Settings** opens at Folders. The four screens kept their addresses, so old bookmarks and
  the links between screens still arrive. Devices is there only at the engine's machine.
* Checked in a browser at 1280 and 375 pixels wide and in the Windows app, with 400
  **synthetic** photos. **Not yet seen** in the phone app.

As built for v0.2 (the native Windows app, `NeonSift.Windows`; so far the shell, browsing, search and filters, and the settings):

* **The window behaves as today's does.** It says that the engine is starting; keeps the
  screens, under a strip, while the engine is started again; and gives way to the reason, *Try
  again* and where the log is when the engine is given up on. What is shown when, and in which
  words, is `EngineSession` and `EngineNotice` in `NeonSift.EngineHost`, and the status strip's
  words are `StatusText` in `NeonSift.Presentation`. Both Windows apps use them.
* **One copy for each data folder**, across both apps: either brings the other's window forward.
  The window carries a mark with the name of its data folder, so with copies open on two folders
  the right one is found.
  The drive notices, the window's icon and the paths are one set of files, which today's app
  borrows from the new project until the switch.
* **Closing** cancels what is loading, then closes the live view, the drive notices and the
  engine, and last the logs. Each is given 15 s, and one that fails or hangs is logged and passed
  over. Writing that to the log has the same limit, since the disk may be what is stuck. So the
  app always ends (`ClosingSteps`). WinUI itself does not always end the process: with a screen
  reader attached and a photo opened, `Application.Exit` returned and the app stayed, unseen.
  Why was not found. So 3 s after everything above is closed, the app ends its own process.
* **The app keeps a log of its own**, `logs\app.log` beside the engine's, with what it could not
  do and what stopped it.
* **Colors** are the style guide's, dark always, and Windows' own in high contrast.
* **`scripts/check-app-opens.ps1`** opens the published app and reads its window as a screen
  reader would: it opens, a second copy ends and brings back the window on its own data folder, an ended engine comes back, closing leaves nothing
  running, a missing engine is said, and with photos cataloged it lists them and their folder,
  opens one and still ends when closed. A folder chosen is a filter in use, a search with no
  model says that search is not ready, and *Show all photos* brings them back. The search
  model is offered over the photos, *Get it* goes to its card under Settings, Engine, and
  Folders, Devices and About each show what they are for; the check downloads nothing and
  turns no access on. On the map it opens one photo, a web, and a web with a stack and from it the strip, without the map's pictures. CI runs it on ARM64 and x64.
* **A resource taken by its name cannot be cast to its type once compiled ahead of time.**
  `(Storyboard)Resources["…"]` works in an ordinary build and ends the native app as it starts.
  Resources are named in the XAML (`x:Name`), or used from a visual state.
* **The folders** are a tree, a level at a time: *All photos*, then each watched folder with
  its drive's name, marked *not connected* while the drive is away. A level is asked for when
  it is opened. When the library changes, an open folder gets what a scan found inside it and
  loses what is gone, and a closed one asks again when it is opened (`FolderChanges`).
* **The photos** are a grid that makes only the cells in view (`ItemsView`). Photos come from
  the engine 100 at a time as they are scrolled to (`PhotoPages` in `NeonSift.Presentation`),
  and at most 300 pictures are kept. Pictures come through `IPictureSource`, and each is
  decoded no larger than the cell it is drawn in (`PictureFit` reads its size from its first
  bytes): a thumbnail is 384 pixels and a cell 176 wide. What that saves has not been measured.
  A page or picture that fails is tried again, after 1, 2,
  4, 8 and then every 15 s, for as long as it is in view and the window is open (`Retries`).
  A picture the engine says it does not have (404) is not asked for again. A
  cell says *offline*, *missing* or *waiting* in words, not by color alone. The first photo of
  a month carries the month's name. Scan progress is the status strip's, and photos that arrive
  while looking are added as the engine reports them.
* **A late answer never replaces a newer one.** Every screen asks through `Latest`: beginning
  a new turn cancels the one before, and an answer is used only while its turn is the latest.
* **One click, or Enter, opens a photo**, as in today's app (#169). Selecting is the tick on a
  photo, Ctrl+click, Shift+click for a range, Space, Shift+arrows and Ctrl+A; and, with no
  keyboard, *Select* and *Select to here* in the menu, which press-and-hold opens by touch.
  A selected photo has a tick and a border, and a screen reader hears *selected*. The count
  and what can be done with the selection (*Copy*, *Show in Explorer*, *Select none*) stay
  above the grid. Copying or dragging out takes 200 of them.
* **Albums** (`AlbumsPage`, `AlbumDialogs`, #171) is the third item of the menu: a tile for
  each album with its newest photo, its name and its count. An open album is `LibraryPage`
  again, given the album: the same grid, search, filters, selection and viewer, without the
  folder tree, without *Identical files*, which are the whole library's, and without the
  *Folder* filter, which goes to the tree. The album is
  not among the filters the person sees: it is added to what the engine is asked
  (`AlbumPhotos.In`), so *Clear the filters*, Back and the search history can never leave
  the album, and Back with nothing before it goes to the albums. The filter lists still
  offer every camera and file type of the library, not only those in the album.
  *Add to album* is above the grid for a selection, in the menu of a photo and beside an
  open photo. It asks for an album there is or the name of a new one in one dialog, and a
  name the engine refuses is said in that dialog, which stays open. Which photos are meant
  is `AlbumPhotos.IdsAsync`: the selection's identifiers, or, after *Select all*, every
  photo of the list from its first to its last as the engine has it, less the ones taken
  out, so pages never scrolled to are in it. Which photos were taken out of "all" is copied
  when the command is given (`PhotoTargets.Except`), so clearing the selection while the
  list is read does not change what the command means. They go 50,000 to a request. The
  selection stays afterwards. *Take out* is offered only in an open album and says that the photos
  stay in the library; what a search found is then searched for again, since such a list
  does not follow the library. An open album is asked for again when the person comes back
  to Albums, as nothing reports a photo added to it from Photos, and the list of albums
  follows the library while it is shown. What was done is said aloud too (`Live.Say`).
  *Rename* and *Delete album* are in the album's menu, on its tile
  (F2 and Delete too) and over the open album; deleting is a second dialog whose default is
  Cancel and which says how many photos stay. What is said is `AlbumsText`, tested.
  On a phone or in a browser (`Albums.razor`) the albums are listed and an album opens in
  the photo grid with the viewer; nothing there changes one, and there is no search or
  filter inside an album yet.
* **Tags** (`TagDialogs`, `TagsText`, `TagPhotos`, #172). *Tags* is above the grid for a
  selection, in a photo's menu and beside an open photo. It opens one question: the tags
  those photos have, each with how many of them it is on and a button that takes it off,
  and a box that adds one, which offers the tags there are as a name is typed
  (`TagsText.Suggestions`). Each change is made as it is asked for and said aloud; the
  question stays open until *Done*. Which photos are meant is worked out as for albums, so
  *Select all* means every photo of the list, 50,000 to a request. An open photo lists its
  tags among its facts. *Tag* in the toolbar is a filter like *Camera*, with several tags
  at once; under its list, *Rename or remove tags…* opens every tag with *Rename* and
  *Remove*, and removing is a second step in the same row that says how many photos have
  it and that they stay, with *Keep* as the button the keyboard is on. A tag removed while
  it is a filter is taken out of the filters. Photos shown for a tag are asked for again
  when tags change. On a phone or in a browser the tags a photo has are among its facts
  and *Tag* is among the filters (and in the address, `tag=`); nothing there changes one.
* **Found by name** (#166). A photo a name found has *By name* on it in the grid, and its
  tooltip gives its file name with the reason; a screen reader hears *found by name*. The
  line over the results says how many were found by name, and when the words are the name
  of a tag or an album, that they are and that its photos come first. When only names
  could be searched it says so and points at Settings, Engine (`SearchText.Summary`).
* **The selection is of photos, not of places** (`PhotoSelection`, #169). It holds the
  photos' identifiers. A place in the list holds another photo as soon as the library
  changes, and not only when a photo is found: a photo is listed by when it was found until
  its date is read, and then moves, with the number of photos as it was. A selection of
  places (which this was until #169) then meant photos nobody chose, and nothing said so;
  with albums and tags that would have put the wrong photos in them. So:
  * a photo ticked by itself is remembered as that photo, with what the grid knew of it;
  * a stretch (Shift) begins at a photo too, the one last ticked, and ends at the photo
    clicked: where the two are is looked up when the stretch is made, since either may
    have moved (`PhotoSelection.Anchor`, `PhotoStretcher`). It is asked for as identifiers:
    from what is already fetched when the whole of it is, and otherwise from the engine
    (`PhotoPages.BetweenAsync`, `GET /assets/ids`), never part one and part the other.
    When the photo it began at has left the list, the one clicked is selected and the
    next stretch begins there;
  * a stretch longer than one answer (50,000) takes several, each a reading of its own.
    Each carries the list's revision; when two differ the list changed in between and the
    stretch is read again from the start, three times at most, and then given up with a
    message, nothing selected;
  * an answer that was waited for is dropped when the person did something else with the
    selection meanwhile (Escape, a tick, *all*): `PhotoSelection.Version` says so;
  * *all* is kept as a word and not a list: every photo of the list less the ones taken
    out since, so all of 100,000 is selected and counted at once, asks the engine nothing,
    and includes a photo that arrives later;
  * a cell is selected when the photo it shows is, whatever place it is in;
  * a command takes the photos themselves (`PhotoTargets`, `SelectedPhotos`): the known
    ones as they are, the others asked for by identifier, 200 to a request
    (`GET /assets/batch`), and for *all* the list from its first place. One that has left
    the library is left out, and the copy says how many it could not reach;
  * the selection is let go when another list is shown (another folder, search or
    filter), since *all* was all of that one. It is kept when the library changes.

  *Not handled:* a selected photo that leaves the library is still counted until the
  selection is made again. A stretch is held as every one of its identifiers, some
  megabytes for 100,000. A paired device may ask for the identifiers, as for any page of
  the photos it may list; phones and browsers have no selection and do not.

  Measured 2026-12-30 on the X2 Elite (`measure-selection` in `NeonSift.Benchmarks`), in a
  made-up catalog of 100,000 photos, read from the catalog without the request and its JSON,
  median of 15: the list's revision 11 ms; where a photo is 7 ms, first, middle or last, as
  it counts the photos before it and does not use the index; 50,000 identifiers 6 ms from the
  start and 10 ms up to the end, since `OFFSET` reads and drops what it skips; one whole
  answer (revision, two places, 50,000 identifiers) 32 ms, so a stretch of all 100,000 is
  two answers and about 65 ms in the engine. 200 photos by identifier, the most one copy
  takes: 0.5 ms in one request, against 1.9 ms and 200 requests one at a time. With a filter
  the engine holds the whole filtered list in memory, as it does for its pages.
* **One photo large** covers the window: zoom, its details, next and previous, *Show in
  Explorer*, *Open*, *Copy*. The folders and the grid are taken away while it is open, so
  neither Tab nor a screen reader reaches photos behind it, and closing it puts the keyboard
  back on the photo that was open.
* **The search** is a bar over the folders and the photos: the words, sent 280 ms after typing
  pauses or at Enter; and under them the filters, in a toolbar that is always shown (below).
  `/` or Ctrl+F puts the cursor in the
  box, the `/` by its character, so on any keyboard. Enter on the search already on screen
  runs it anew, as no step for Back: what a search found does not follow the library by
  itself. Escape in the box takes the words and the photo being compared with, and keeps the
  filters (`SearchBox.Escaped`): they are in view all the time and each has its own way off.
  *Show all photos* is the one button that clears everything. In today's app, for phones and
  browsers, Escape still clears the filters too. What
  the bar sends when, and what a tick or a folder chosen makes the search, is `SearchBox`;
  what is said about the photos on screen is `LibraryText.Note`. What a search is (`SearchQuery`), how filters are worded (`FilterText`) and what a
  search says about itself and every way it comes to nothing (`SearchText`) are shared with
  today's app, so both ask the engine the same and get the same photos.
* **The filters are a toolbar, always shown (#199).** A WinUI `CommandBar` under the search
  box holds one button for each kind of filter: *Taken*, *Drive*, *Folder*, *Camera*, *File
  type*. Nothing is opened first to reach one. Taken, Drive, Camera and File type each open
  their own list (two days; or boxes to tick, several at once, the list staying open);
  *Folder* puts the keyboard in the tree, which is where a folder is chosen. A filter in use
  says what it is set to (`Camera: Maker 7`, `Camera: 2 chosen` with the names in the
  tooltip) and has a button after it that takes it off, after which the keyboard is on the
  filter's own button. A folder and its drive are one filter: the folder has the button, and
  the drive is named beside it, with a tooltip saying it is taken off with the folder. The
  names behind a count are also the button's help text, for a screen reader. What each says,
  whether it is in use and what is left without it is `FilterText.Slots`, tested.
  * *Narrow window.* The bar's own overflow puts what does not fit under its "More" button,
    a filter and its remove button together, and the lists open from there as well. The last
    filters go first and one in use outstays those that are not (`FilterSlot.GivesWay`). The
    bar takes a button back only when it is itself made wider, so it is made to fit anew
    whenever what the filters say changes, but not while a list is open: the button the
    list hangs from could move from under it. Whether one is open is asked of the lists
    themselves, not counted. Fitting anew takes the buttons out and puts them back, so the
    bar is laid out at once and the keyboard then put back on the button it was on; without
    the layout, about one time in four the keyboard was left on the tree.
  * *Keyboard.* The toolbar is one stop for Tab, with the left and right arrows between its
    buttons. `CommandBar` leaves each button a stop of its own, so the part of it that holds
    them is set to one stop once the bar has loaded; "More", when shown, is the stop after.
    That part is found by its name in the bar's template (`PrimaryItemsControl`): a shortcut
    to check when WinUI is upgraded. The log says when it is not found. The arrow keys are
    the bar's own; the opening check presses them (step 7).
  * *Tried 2026-12-30* on ARM64 with 100,000 photos, through UI Automation and the keyboard:
    two cameras ticked without the list closing; at the window's smallest width (480) File
    type under "More" with its remove button, its list opening from there, and back in the
    bar when a filter taken off left room; arrows between the buttons, Tab leaving the bar in
    one press; *Folder* to the tree; a folder chosen in the tree shown and taken off in the
    bar; Escape in the box with two cameras ticked, which kept them. The opening check now
    also sizes the window to 1024 by 768, where every filter must be in the bar, and to 480
    wide with a folder chosen, where it finds the ones that left under "More". *Not tried:* Narrator reading the bar, high contrast, text size
    (the remove buttons are 40 wide and a long *Taken* label may crowd the bar at 200%),
    and the mouse.
* **What a search found is a list like any other** (`PhotoPages.Found`): the same grid, viewer,
  selection, Copy and drag as when browsing, closest first, with no month labels.
* **A folder chosen in the tree is the search's place**, one of its filters: the words and the
  other filters stay, and it shows as a filter in use. The tree follows the search too, after
  Back, after a filter is taken off, opening the folders on the way (`LibraryText.PlaceOf`).
  With several drives chosen nothing in the tree is chosen.
* **Back and Forward** are buttons, Alt+Left and Alt+Right, and the mouse's own buttons. No
  browser keeps the history here, so `SearchHistory` does, with a browser's rule: one stretch
  of typing is one step. Back closes an open photo and does nothing more; the search bar is taken away with the rest while a photo
  is open. The keys are heard on their way down to whatever has the keyboard, since the
  photos, the tree and the viewer each take the arrows for themselves.
* **The menu** is in the title bar: *Photos* and *Settings*. The library is hidden, not let go
  of, while Settings is shown, so it is as it was left on the way back. Settings is hidden
  the same way, which does not unload it, so its parts are told: a pairing code is taken
  down as Settings goes behind the photos, and each part asks again on the way back.
  Settings made anew for an engine that started again opens on the part that was open
  (`SettingsParts`).
* **A search is offered again when more photos can be searched** (v0.3.1, #281). A search looks through what is searchable at that moment, and what it
  found is a fixed list, in the Windows app as in a browser: made halfway through a first read, it never showed the photos read
  after it. It is not made again by itself, since that would move photos from under the pointer. Instead the line above the photos says "More photos can be searched now." with
  **Search again**, in room that is there already, so nothing moves; on a phone, where the line has no such room, the button lies over the photos.
  `SearchCatchUp` in `NeonSift.Presentation` decides when: while photos are being read, once a tenth of what was searched is new, and at least 50; when
  the reading ends or is held, at any new one. It counts from what the engine says it is doing and asks for nothing. It says it once, and another search starts it
  anew. *An answer can be older than the status.* A large library is searched as it was last read (8.3), and a run can end while a search is being answered. The
  engine says so with the answer (`SearchResponse.IsBehind`), and where the status has more photos than were searched, the offer comes with the answer: at rest no
  other status follows. **Search again** sets `SearchRequest.UpToDate`, and that search waits for the index (185 ms more at 100,000 photos), so one press is
  enough, and photos that cannot be searched at all are not offered again and again. In the Windows app the offer is not shown while photos are selected, and the
  count is cut short for it where there is no room for both; in a browser no wider than 1250 px the button lies over the photos, as on a phone. After the press the
  keyboard is on the first photo. It is not offered for a search that only names could answer. A search inside a filter is offered it too, though the new photos may all
  be outside the filter: the engine is not asked. **The map does not offer it:** it shares its search with Photos, where it is offered, and its markers
  would all move.
* **The map in the Windows app** (v0.3, #250 to #257). *Map* is in the title bar, between *Albums*
  and *Settings*.
  * *The control* is `PhotoMap`. What it does with a drag, a wheel, a pinch, a key and time is worked out
    in `NeonSift.Presentation` and tested there: `MapViewport` (what is in view), `MapMotion` (how it
    moves), `MapTileLine` (which picture to ask for next, six at a time). The control draws and passes on
    what the hand did. Only photos and groups in view have a button.
  * *It rests at whole zooms.* In between, the pictures are stretched and their text is soft. A notch of the
    wheel is one zoom, and a pinch goes on to the nearest once the fingers are off. Levels a zoom only passes
    through are not asked for.
  * *Only a map that is seen asks for pictures.* Behind another screen, an open photo or the grid, those on their way are given
    up and none is asked for or tried again; those still to come are asked for when the map is seen again
    (`MapPage.WatchMap`, `MapTileLine.IsWatched`). Step 17 of `scripts/check-app-opens.ps1` counts them at a server of its own.
  * *It opens on the world*: as far out as leaves no empty band, and in a wide and low window one zoom closer
    than that, or every photo would be there three times side by side.
  * *The screen* is `MapPage`, and `MapPhotos` decides what is on it. It says how many photos are on the map,
    how many have no position, and that a search shows at most 120. **Photos and Map share one search**: what is
    searched or filtered in one is so in the other. A folder is chosen in the tree, so on the map that filter
    is there only while it is in use, and choosing it goes to the tree. *Identical files* is not offered there.
  * *The question* comes the first time and holds the words of `MapText`. *Not now* lasts until the app is
    started again; then, and while pictures are off or missing, a line over the map says which it is,
    and it goes by itself when none in view is missing, also when those now in view are ones that were kept.
    When the engine does not say which photos are where, three tries in a row, the screen says so and keeps trying; the markers stay. The credit is in the corner whenever the map's pictures are on, with nothing over it.
  * *Ctrl+F* is heard by the window and sent to the screen that is shown. A screen that is hidden is still in
    the window, and with the keyboard in the title bar it could have taken the key.
  * *A marker is a photo* (`MapMarker`), 60 units wide. A group shows its newest photo, or the best match of a
    search, with a second sheet looking out from behind it and its count. A screen reader is told how many
    photos and where. The thumbnails are the ones the grid keeps, fetched by the same code (`PicturePlace`).
  * *Choosing one photo* opens it. *Choosing a group* spreads its photos around it as a web (`MapWeb`), which the map moves for so that
    all of it is in view. It has as many places as there is room for: 22 in two rings, 12 or 8 in one, or rows with the group in the
    middle where those have more places, as in a low or narrow map or where the world ends, down to two. A group with no more photos than that is shown whole.
    Otherwise the last place is a stack, which looks like a group's marker and says how many photos it stands for (**+16**; to a screen reader
    "16 more photos. Open all 37 photos."). Choosing it opens the strip under the map (`MapStrip`) with all of the group's photos; the strip makes
    only the cells near those in view. Without room for two places, and while the question about the map is asked, a group opens in the strip at once.
  * *A photo opened from a web* is followed by all of the group's, also those the stack stands for. Closing one of those goes back to the stack.
  * *Closing.* Choosing the group again closes the web or the strip, and so do Esc and a new search; a web also
    closes with a zoom, a click on the map, when its middle is moved out of view, and when the window gets too small for any. One that no longer fits is laid out anew with fewer photos. The
    other markers are dimmed while a web is open, and not in high contrast. What a choice comes to is in `MapChoice`. A web whose
    group gets more photos, or fewer, while it is open is laid out anew when they need another number of places; the strip stays the strip.
  * *In the strip* the first choice of a photo rings its place on the map and the second opens it, which a
    line over it says. *Zoom in on these* goes closer until all of the group is in view: choosing a group no longer does that. It is not
    offered when the map is as close as it goes.
  * *Show in a grid*, beside the map while a web is open and over the strip, shows the same photos in the photo grid, to
    select, tag and put in albums. It is a `LibraryPage` laid over the map, as one is over the albums, and lists
    exactly the photos counted (`PlacePhotos`): those of the group, or those in view. So it has no search and no filters. The map
    under it is left as it is, and the way back is to the same view with the same group open. It is not called "Open in Photos",
    which on Windows is an app of Microsoft's.
  * *Photos near here*, on an open photo with a position, goes to the map around it at zoom 14, a few miles across, with the place
    ringed. The map then has every photo on it: the search is set aside, *Back* on the map brings it again, and Photos still has it, with the
    photo still open, whatever other screens were looked at on the way, unless something was searched for on the map meanwhile (`SharedSearch`). With the map's pictures off, the question or the line over the map
    leads to turning them on. With them on, the tiles around the photo are asked for, as when the person zooms in there; the question says that (11.12).
  * *Photos in view* is a switch, kept in `map-strip-follows.txt` in the data folder. While it is on, the strip holds the
    photos in view and says how many, a quarter of a second after the map comes to rest. Choosing one rings its place and does not move the map. A
    group that is opened takes the strip's place until it is closed; moving the map by hand closes one that is in the strip. The photo chosen stays chosen
    while it is among the first hundred in view.
  * *With no pictures* the line over the map says which it is, and the markers and the strip go on working. A server on the same computer
    that refused, and then one that was gone, were each tried, and the pictures came back by themselves: 60 s after a server that had
    refused gave them out again, as the engine waits a minute before it asks again, and 13 s after one that had been gone was back.
  * *Closing a photo* goes back to where it was opened from: the marker, or the web or strip with the photo
    last looked at. Photos added or gone meanwhile are in both.
  * *Measured* on a Snapdragon X2 Elite, on battery, native build, 150% scaling, 700 made-up photos, no pictures of the map, with
    temporary code that set the map moving: a drag across up to 109 markers ran at 60 frames a second, 1 in 100 frames taking 19 to 28 ms and
    the slowest 49. A zoom out that brings in a screenful of markers has frames of up to 67 ms, and one in of up to 59. The
    map's own work was 8 ms in the slowest frame. On mains, with the 100,000-photo library: 5.2, "v0.3 on the same library".
  * *Checked* in the published ARM64 app with 245 made-up photos and a tile server on the same computer: the
    question, both answers, a refused address, a server that stops giving pictures, drag and
    pinch by made-up touches, the arrow keys, Tab to the groups, and a camera chosen on the map giving the same 77 photos
    in Photos. Of the photos on it: one photo, webs of 7 and 12, strips of 25 and 60, each opened, a photo in them opened
    and closed again, the ring, a group across the date line, a search, a low window, and a photo added while its group was open. *Not tried:* keys and touch in
    a web and the strip, a strip of more than 100 photos, a real touch
    screen or touchpad, a mouse's wheel in the published app, OpenStreetMap's own server, Narrator, high contrast, x64.
* **The map in browsers and on the phone** (#236, #260 to #263), `Map.razor` in `NeonSift.UI`.
  * *What is shared* with the Windows app is everything that decides: `MapPhotos`, `MapViewport`, `MapWeb`, `MapChoice` and the
    words of `MapText`. `map.js` has Leaflet move the map and lay out its pictures, draws what it is told, and reports where
    the map came to rest and what was chosen. Only markers that are new, gone or changed are sent to it.
  * *Leaflet* 1.9.4 is three files in `NeonSift.UI/wwwroot/leaflet`, as they are in the package. `eng/licenses/config.json` has the version, where
    they came from and their hashes, and `scripts/license-inventory.ps1 -Check` fails in CI when one is another file.
  * *The address* holds the search as on Photos, and where the map is: `map?q=dog&at=47.60621,-122.33207,12`. Moving the map
    replaces the newest step in the browser's history and adds none, so Back goes to what was there before. A bookmark of a place opens
    there; with no place in it, it is the whole world, as on Windows.
  * *The pictures.* A browser at the computer is asked the question and can turn them off. A paired device is told that they are turned on in NeonSift on the computer, under
    Map, and has the photos in their places meanwhile. While they are off or missing it looks every five seconds, and otherwise every thirty, so it has them
    soon after the yes. A picture that did not come is tried again after 5 s, then less and less often, up to once a minute.
  * *Nobody looks, nothing is asked.* While the page is hidden or a photo is open over the map, no picture is asked for, also not because the map
    was turned on meanwhile, and those on their way are given up; they are asked for when the map is seen again. One that leaves the view is let go of at once.
    A browser ends such a request by itself. Android's web view does not say that a page gave one up, so there the page numbers its requests and says
    which it has left (`MapTileRequests`), and `ThumbnailBridge` ends those.
  * *Whether the map is on* can fail to be had while the photos come. The page then says so and asks again every five seconds.
  * *The keyboard.* Markers are drawn half a window past the edges, for dragging; those out of view are `inert`, so neither Tab nor a screen reader comes to them.
    After an answer about the pictures the keyboard goes to what took the place of the button, and to the question itself, not to its yes.
  * *A small screen.* On a phone a web of more than 8 photos is in rows: upright three across, with about 20 places. It stays clear of the zoom buttons. When the phone is turned, the web is laid out anew. When the strip
    takes its room from the map, the group it is of is brought back into view.
  * *Checked* in Chromium at 1024 by 768 and, as a phone, 360 by 740, with 247 made-up photos and a tile server on the same computer: the question, both answers, a
    web, a strip, a photo opened from each and Back, a server that refused and gave pictures out again, the map turned off and on
    elsewhere with the page open, also behind an open photo, a hidden page, and drag and pinch by made-up touches. The page asked nobody but its own host. *Not tried:* a real phone,
    the Android app's web view, Firefox, Safari, a screen reader, OpenStreetMap's own server.
* **Settings, Folders** lists the watched folders with their photos and whether their drive is
  connected, following the engine; takes one out of the catalog in two steps, the second
  saying that the files stay; scans for changes; and adds a folder with Windows' own folder
  picker. A folder added or removed tells the library's tree at once, since an empty folder
  changes nothing the engine reports. The words are `FoldersText`, which today's app uses too. Seen on the 100,000
  synthetic photos, with the two steps taken as far as *Keep*. **Not tried yet:** the
  picker, adding and removing for real, and a scan started from the button.
* **Settings, Engine** shows the engine's details, with the backend in use and, under it, why
  a better one is not. Below are two cards, each shown only while there is something to
  decide. *Search model* says whose model it is, its license and where it is fetched from
  before the button that downloads it; then how far the download is, with a way to stop it.
  *Snapdragon NPU* says whose software it is and where its license is before the button that
  accepts it and has Windows install it. When what was asked for from the card has arrived,
  the app starts the engine again by itself; what is found ready when the screen opens waits
  for a button. The two cards share the one engine: what one has ready waits while the other
  is still fetching or installing, and the engine then starts again once for both
  (`SharedRestart`). The settings come back on the Engine part afterwards. What the cards say is
  `EngineText`, and the asking again and the starting again are `SetupWatch`; both are tested.
* **The offers.** While the person has not answered, the search model and the NPU are each
  brought up once in a strip over the photos, as in today's app. The first button goes to the
  card in Settings, Engine, with the keyboard on its button; *Not now* is remembered by the
  engine. Nothing is downloaded and nothing is asked of Windows from the strip. The strips
  are asked about again on the way back from Settings, and *Not now* tells the engine only
  while the offer still stands: to the engine it is the same request as stopping a download,
  so a strip left on the screen must not stop one started in Settings (`SetupOffers`). An
  answer that arrives late never brings a strip back (`OfferTurns`). Seen on a
  Snapdragon PC with the model installed: the NPU's strip and card, *Set it up* and *Not now*.
  **Not tried yet:** a download of the model, accepting the NPU's license, and the engine
  starting again after either.
* **Settings, Devices** has the switch for access from other devices, which is the app's own:
  it is written to `app-settings.json` and the engine started again, never asked of the
  engine. With access on it shows where this computer answers a paired phone and the
  certificate's fingerprint, and pairs a device: a code that counts down, with the QR square
  for the NeonSift app drawn black on white whatever the theme, taken down when it runs out,
  when it is used (the device that used it is named) or when the screen is left or hidden
  (`DevicesText.Step` decides each second). Paired
  devices are listed and removed in two steps. The Windows app starts no web host, so there
  is no address for a browser here. The words are `DevicesText` and `PairingText`. Seen on
  the test library: access on and off, with the engine started again each time and the
  settings back on Devices; a code and its square, and hiding it. **Not tried yet:** pairing
  a phone, the list with a device in it, and removing one.
* **Windows Firewall on the Devices screen.** A phone that the firewall stops sees only
  that the computer does not answer, so while access is on, and the app started the engine
  itself, Devices reads the firewall and says what it found. Reading needs no permission:
  which kinds of network the computer is on now and how the firewall is set for each come
  from `INetFwPolicy2` (CsWin32, on a thread of the pool), and the rules from the registry,
  where Windows keeps them as text (`...\SharedAccess\Parameters\FirewallPolicy\FirewallRules`,
  and the policy store). What they mean is `Firewall.Look` in `NeonSift.Presentation`,
  tested: a firewall that is off lets everything in, "block all" lets nothing in, a rule
  that blocks beats one that allows, and what no rule speaks of is blocked. A computer can
  be on two kinds of network at once (a VPN is often Public beside a Private Wi-Fi), and
  NeonSift does not know which one the phone is on, so shut on any of them is said, as
  "open on this, not on that". An allowance for some addresses only is not counted, unless
  they are "the local network". Where policy has Windows ignore rules made on the computer
  (`LocalPolicyModifyState` says so), only policy's rules are counted and no rule is
  offered. **Allow through Windows Firewall** runs `netsh advfirewall firewall add rule`
  for the engine's program, TCP, the LAN port, `remoteip=LocalSubnet`, on the Private and
  Domain kinds that are shut, started with the `runas` verb so that Windows itself asks
  for an administrator (`Firewall.Fix`, tested, builds the command and gives none for a
  path it could misread). **It never opens a Public network** (the screen says how to make
  the network Private in Windows) **and removes or changes no rule**: where a rule blocks
  the engine, which Windows adds when its own question is closed or answered No, the
  screen names the rule and says where to delete it. The firewall is read again just
  before the command, which is not run if anything moved, and again after it, and what
  was read is what is said. Not being able to read the firewall is logged and said in one
  quiet line. **Limits:** other firewalls and VPNs are not seen, so the screen says only
  that Windows Firewall "is not stopping" devices; rules that Windows keeps for a service
  or a Store app, and rules from an MDM store, are not weighed; the rules are read from the
  registry, whose text Windows does not document (a line not understood is left out, which
  errs toward "in the way"). The rule stays when access is turned off and after an
  uninstall or a move, which have no administrator to remove it: with access off the
  engine listens on loopback only, so it opens nothing, but it names a program in a folder
  the user can write to, so whatever runs as the user and takes the engine's place gets
  that allowance (one port, local subnet). Seen on the X2 Elite, in a debug build: the
  answers read from the real firewall (not stopping; open on Public and shut on Private,
  which was this computer's real fault; shut on both, with the button for Private alone).
  The button was pressed once there (30 December 2026), for a stand-in engine path with a
  space in it and no rule, on a Private and a Public network: Windows asked for an
  administrator, and after Yes the screen read back "now lets paired devices reach
  NeonSift on a Private network", with the warning kept for the Public one and no button.
  Windows held one new rule (`Action=Allow`, `Dir=In`, `Protocol=6`, `Profile=Private`, the
  port, `RA4=LocalSubnet`, `RA6=LocalSubnet`, the program, the name) and nothing else was
  added or removed. **Not tried yet:** answering No, a standard user with another
  account's administrator, Narrator, high contrast. CI publishes the Native AOT build;
  this screen was not opened in it.
* **Settings, About** says what NeonSift is, shows its own license, names the two things it
  uses and does not contain (with whether each is on this computer), and lists everything it
  is built from. A line opens to its license, one at a time, and to its own third-party
  notices where it has them; the texts are on the screen only while a line is open. A find
  box narrows the lists. The Android app's packages and the build's are made when asked for
  or when something is typed, since they are most of the lines. All of it comes from the
  inventory inside the app: no request is made to show a license. What is listed is
  `AboutText`. Seen on the test library: the screen, finding a package, opening its license,
  and the two longer lists.
* **An error nothing expects** is put in the app's log and said in place of what could not be
  shown, with *Try again* where asking again can help. The words on screen are the app's own
  and name the log; an exception's text is not shown.
* **Identical files (#168)** is a button at the end of the filters' toolbar, the first thing to
  go under "More". Its screen covers the library as an open photo does, with what it covers
  taken away, and Back (the button, Escape, Alt+Left, the mouse's Back) returns to the photos
  with the keyboard on the button that opened it. It says how many groups there are and the
  space the extra copies take; then each group with one picture, how many files it is and the
  size of each; and each file with its name, its folder and drive, when it was last changed,
  and **Show in Explorer**. A file on a drive that is away says so and its button is off.
  The screen says, whatever it lists, that NeonSift never deletes or moves a file. Groups come
  50 at a time, with *Show more groups* (`DuplicateList`); none found, and none found while
  photos are still being read, each say so (`DuplicatesText`). The list is asked for afresh
  each time the screen is opened, and does not change under the person while it is open: if
  the groups changed before *Show more groups* was pressed, no more are added, the screen
  says so, and *Show the list again* starts it from the top. After *Show more groups* the
  keyboard is on the first new group. Pictures still loading are kept when the next page is
  asked for, and ended when the screen is closed (`DuplicateList.Lifetime`).
* **Find similar photos** is in the viewer and in a photo's menu, within the filters in use.
* **Without a model** filters and folders work, and a search says *Search is not ready* with
  the engine's own reason.
* **Seen and tried:** the search, the filters, Back and Forward, the tree following them and
  Find similar, on the 100,000 synthetic photos, by reading the window as a screen reader does
  and by pictures of it; `/`, Enter, Escape, Alt+Left and Alt+Right by keys sent to the window.
  **Not tried yet:** the mouse's Back button, the arrows over a zoomed photo,
  the day pickers, several drives, a watched folder inside another, high contrast, a real screen reader, a drive
  notice, dragging out, the grid's frame times and the measurements at 100,000 photos against
  11.14. Dragging a box around photos is not built.

As built in sprint 9 (the Windows app):

* **One window** showing the same screens as the web host, in a `BlazorWebView` (WebView2,
  which Windows 11 has). Launching `NeonSift.exe` starts the engine; there is nothing else
  to run. While the engine starts the window says so; if it cannot be started the window
  says why, with *Try again*. If the engine stops later, a strip across the top says it is
  being started again and the screen reloads when it is back (a search in progress is not
  kept). If it cannot be brought back, the window is the reason, *Try again* and where the
  log is, the same as at a failed start.
* **Choose a folder…** on Folders opens the Windows folder picker in place of the text box.
* **Show in Explorer** in the viewer opens the photo's folder with the file selected. Not
  offered when the file is missing or its volume is not connected.
* **A drive NeonSift knows being connected** is noticed by the engine, which scans it; the
  app adds a Windows notification when its window is not in front. Drives it has never
  cataloged get none. **Not yet seen working**: it needs a real drive to be plugged in, and
  whether an app without a package identity may show the notification is untested. The
  drive is picked up either way.
* **The UI reaches native things through `IHostShell`** (`HostContext.Shell`), which the
  web host leaves empty; components show the buttons only when it is there.
* Not built: tray presence while indexing (the engine stops with the window, decision 5),
  and settings.

Measured in sprint 9 on the X2 Elite, the published folder (app self-contained, engine
native), a catalog of 360 **synthetic** photos already embedded, files in the OS cache:

* Launch to the Photos screen with its first thumbnails drawn: 0.6 to 1.8 s over three
  runs, the slowest being the first run of a freshly built folder.
  A first search, typed as soon as the screen was there, was answered 0.6 to 0.7 s later
  (that includes loading the text encoder on the NPU from its compiled form).
* Memory with Photos open after one search: app 94 MB private, WebView2's six processes
  285 MB, engine 131 MB private (879 MB working set, most of it the mapped model).
* The folder is 557 MB: app 272 MB, engine 285 MB, of which Qualcomm's `QnnHtpPrepare.dll`
  is 185 MB. The Windows App SDK's own AI libraries (53 MB the app never loads) are left
  out. The x64 folder is 290 MB (no NPU libraries) and runs, tried under emulation on the
  same machine. (Sprint 15: without Qualcomm's libraries the ARM64 folder is 328 MB: app
  275 MB, engine 53 MB.) Trimming the app is not tried. The engine's start on a large catalog was measured in sprint 12 (5.2); the app's
  first launch after a restart of the machine was not.

As built in sprint 7 (search):

* **Search box** at the top of Photos. Results take the place of the contact sheet and
  *Show all photos* (or Escape) brings it back. A search is sent when typing pauses for about
  a quarter of a second, or at once on Enter; a search overtaken by the next is canceled
  and its late answer is not shown. `/` puts the cursor in the box from anywhere.
* **Results** are the 120 closest photos, closest first, with how many were searched and how
  long it took. They open in the same viewer, which then steps through the results rather
  than the catalog.
* **Find similar photos** in the viewer's inspector, from the catalog or from a result. The
  photo compared against is shown beside the box; typing words replaces it.
* **Filters**: capture date and volume, shown once there was a search (v0.2 has more, and
  shows them always; above). A filter change searches again; a look-alike search keeps them.
* Every way a search can come to nothing says what to do: nothing ready to search yet,
  nothing close enough, nothing within the filters, the model or its text half missing
  (with a link to **Engine**), the engine not answering (with *Try again*).
* Not built: re-running a search when new photos become searchable.

As built in sprint 5 (browse):

* **Photos** — a contact sheet of square frames, newest first, edge to edge, with a label on
  the first photo of each month. Only the rows on screen exist in the page (`Virtualize`
  over rows; the row width comes from a `ResizeObserver`). Arrow keys and Page Up/Down move
  between photos. A photo opens in a viewer with the 1600 px preview and an inspector;
  left/right step through the catalog, Escape closes and returns focus to the photo.
* **Marks.** A photo shows at most one: *File missing* (volume connected, file gone),
  *Offline* (volume not connected; the thumbnail and details stay), *No preview* (with the
  reason in words a person can act on), *Waiting*. Missing wins over offline.
* **Folders** — watched folders with their photo counts and whether each is connected,
  remove in two steps, scan for changes. A folder is named by a path on the engine's
  machine, so the add form is only offered when the browser is on that machine (the web host
  checks the connection is loopback and passes it down as `HostContext`); other devices see
  why instead. The Windows app replaces the text box with a folder picker in sprint 9.
* **Status strip** along the bottom, fed by one SSE subscription per screen session
  (`LibraryWatcher`), which also tells the grid and the folder list when to reload. It says
  when embedding is going slowly on battery or for heat, and when it is waiting for battery
  saver to be turned off or the machine to cool.
* **Engine** names the backend in use ("Snapdragon NPU", "CPU") and, under it, any backend
  that was preferred but could not be used, with the reason.
* The look is deliberately quiet so the photos carry the color: neutral dark grays,
  system fonts only, and the style guide's colors used sparingly (`docs/brand/STYLE_GUIDE.md`):
  cyan for focus and the active item, violet for "like this photo", coral for what is wrong
  or cannot be undone. The screens shown before there are photographs (starting, waiting,
  pairing) sit on the brand's Night with the pulsing mark. Nothing is fetched from the network.

#### 9.1 About, and the license inventory (sprint 15)

NeonSift is built from close to two hundred packages, and a list of them kept by hand was
wrong within a sprint. The list is now written from the build.

* `scripts/license-inventory.ps1` reads each project's `project.assets.json` (what the
  restore resolved, dependencies of dependencies included) and each package's own
  `.nuspec` and license files in the package folder. It uses no network and adds no package.
  A package is **shipped** when a project that is published resolves it (`Engine`,
  `EngineHost`, `Web`, `Maui` for Android, `Windows`), and is marked for Windows, Android or both from the target
  that resolved it; everything else, and a short list of build tools, is **build and test
  only**. So the app must be restored with its Android target before the script is run.
* A license comes from the package: its SPDX expression, or its license file. Where a
  package gives an expression and no text, the standard text in `eng/licenses` is used with
  the package's copyright line. The few things a package cannot say are stated in
  `eng/licenses/config.json` with the reason: names for licenses given only as a file,
  one package that names its license by a dead address, and software carried inside a
  package (the .NET runtime, and the ONNX Runtime inside the Windows ML package, which is
  tied to that package's version so that an update makes the script stop and ask).
  A package whose license cannot be identified stops the script; nothing is guessed.
* It writes two things from the same data: `src/NeonSift.Presentation/Licenses/inventory.json`
  (packages, license names, and each distinct text once) and the tables between two markers
  in `THIRD-PARTY-NOTICES.md`. `-Check` writes nothing and fails when either differs; CI
  runs that in the x64 build job, the one that builds the Android app.
* The inventory and the repository's `LICENSE` are resources inside `NeonSift.Presentation` (about
  1.3 MB, most of it the notices of the Windows App SDK and Windows ML). **About**
  (`/about`) reads them through `LicenseInventory`: the mark, the name, the version, what
  stays on the machine, three links, NeonSift's license, the packages, and what is built
  with but not shipped. A license's text is put in the page only while its row is open,
  one at a time. The page needs no engine: it is the same in the Windows app, a paired
  browser and the phone, and shows a license with no request.
* The search model and the NPU's software have a section of their own, "Not part of
  NeonSift". On the engine's machine the page asks the engine where each stands
  (`GET /system/model`, `GET /system/npu`) and shows the date Qualcomm's license was
  accepted; a paired device is refused those two calls, so it does not make them. If the
  engine does not answer, the two lines are left out and the rest of the page is unchanged.
* The artwork is licensed apart from the code, under CC BY-NC 4.0 (the style guide's
  question 7). The page says so under NeonSift's license, with a link to the license's own
  page; its text is not carried in the app.

### 10. Milestones

Ordered so there is a working, demoable slice early and hardware-specific risk is isolated
rather than sitting on the critical path.

| # | Milestone | Exit criteria |
|---|---|---|
| M0 | **Scaffold** | Solution builds; `aspire run` shows engine + web healthy in the dashboard; engine publishes Native AOT for `win-arm64` with zero warnings; CI green on ARM64 and x64. |
| M1 | **Catalog & browse** | Add a folder → scan, hash, metadata, thumbnails → scroll a virtualized grid in the browser. Unplug the drive; grid still works. No AI yet. |
| M2 | **Search on CPU** | Model manifest, preprocessing, tokenizer, CPU backend, vector index, search API and UI. End-to-end semantic search works on any PC. Benchmarks for the vector scan checked in. |
| M3 | **NPU backend** | QNN backend behind `IEmbeddingBackend`; context caching; throttling; cross-backend recall test passes; throughput numbers recorded for X Elite and X2 Elite. |
| M4 | **Windows app** | MAUI Windows host, engine supervision, folder picker, drive notifications, installer. |
| M5 | **Mobile companion** | LAN opt-in, pairing, Android app. |
| v0.1 | **Hardening** | 100k-asset test library; targets in 5.2 met or explicitly re-set; installer; docs. Done: released 2026-12-29. |
| v0.2 | **Find and organize** | Every feature in the v0.2 table of 5.3 meets its acceptance; a recall figure is recorded; an existing v0.1 catalog opens and keeps its photos and embeddings. |
| v0.3 | **Map** | Photos on the map with the grid's filters, in the Windows app, browsers and the Android app; no request to the map's server before the person turns the map on. |
| v0.4 | **Photos from your phone** | Every feature in the v0.4 table of 5.3 meets its acceptance; the open parts of 11.15 are decided; a copy that is interrupted at any point ends with every photo on the computer once and whole. |
| v0.5 | **People and objects** | 11.13 decided; a named person can be searched for together with a description. |

#### 10.1 Sprint plan

Weekly sprints, Saturday to Friday, starting 2026-12-26. Each sprint is a GitHub issue with
sub-issues for the work; sub-issues are written one or two sprints ahead, not up front.
The reference hardware is a Snapdragon X2 Elite PC and an Android phone.

The dates below were the plan. The work of all fifteen sprints was done between 26 and 29
December 2026, so v0.2 and later are planned by milestone and order of work (5.3), not by week.

| Sprint | Dates | Goal | Milestone |
|---|---|---|---|
| 1 | Dec 26 – Jan 1 | Scaffold and dev loop | M0 |
| 2 | Jan 2 – Jan 8 | Spikes and decisions | M0 |
| 3 | Jan 9 – Jan 15 | Catalog | M1 |
| 4 | Jan 16 – Jan 22 | Media: metadata and thumbnails | M1 |
| 5 | Jan 23 – Jan 29 | Browse UI | M1 |
| 6 | Jan 30 – Feb 5 | Embedding on CPU | M2 |
| 7 | Feb 6 – Feb 12 | Search | M2 |
| 8 | Feb 13 – Feb 19 | NPU backend | M3 |
| 9 | Feb 20 – Feb 26 | Windows app | M4 |
| 10 | Feb 27 – Mar 5 | LAN access and pairing | M5 |
| 11 | Mar 6 – Mar 12 | Android companion | M5 |
| 12 | Mar 13 – Mar 19 | Hardening and v0.1 | v0.1 |
| 13 | Mar 20 – Mar 26 | Backlog after v0.1 | after v0.1 |
| 14 | Mar 27 – Apr 2 | Branding | after v0.1 |
| 15 | Apr 3 – Apr 9 | NPU software on request, and an About page | v0.1 |

Spikes to run during M0, because their answers can change the plan:
WIC under Native AOT · QNN provider acquisition (bundled vs. Windows ML) under Native AOT ·
`System.Text.Json` source generation with unions · Aspire MAUI integration on .NET 11.

### 11. Open decisions

1. **Embedding model and license.** **In use since sprint 6 on the CPU backend; search over
   it works end to end since sprint 7. On one real folder of 360 travel photos, four plain
   descriptions each put the right pictures first; that is a look, not a measurement.** Proposed after spike #26: SigLIP2 base patch16-224
   (Apache-2.0), float export from Qualcomm AI Hub, used on both NPU and CPU; 768-d vectors;
   weights (about 1.4 GB) not shipped in the installer; since sprint 15 the engine downloads
   them when the person at the computer asks (decision 11.9), and they can still be put
   in place by hand. Measured on
   the X2 Elite NPU: 3.8 ms per image, 1.9 ms per text query. The tokenizer is
   `Microsoft.ML.Tokenizers` loading the model's SentencePiece file; it matches the reference
   ids and works under Native AOT. Text-to-image search gave sensible results on a small test
   set. **Measured for v0.2 (#156):** on
   1,279 labeled photos the right one is among the first 10 for 95.3% of descriptions, on
   the NPU and on the CPU (5.2). The model
   manifest keeps this swappable, but changing models means re-embedding the library.
2. ~~**Mobile scope.**~~ **Decided 2026-12-26:** mobile is a LAN companion for v0.1. On-device
   indexing on Snapdragon phones is vNext (F2.7); when it is picked up, the engine core must be
   factored into a library that can run in-process on Android.
3. ~~**QNN acquisition.**~~ **Decided 2026-12-27** to bundle `Qualcomm.ML.OnnxRuntime.QNN`;
   **reversed 2026-12-28 (sprint 15):** NeonSift does not ship Qualcomm's libraries. The
   provider comes from Windows ML's provider catalog, and only after the person at the
   computer accepts Qualcomm's license on the Engine screen. The cost is Windows 11 24H2 or
   later for the NPU, a first use that needs the network once, a WinRT dependency in the
   AOT engine and Windows ML's older ONNX Runtime (1.30.1) for both backends; the gain is
   that the release carries nothing of Qualcomm's and the ARM64 folder is 229 MB smaller
   (557 to 328). See 8.2.
4. ~~**Removable volume identity.**~~ **Settled for v0.1 by what was built (recorded in
   sprint 13):** no marker file. NeonSift never writes to a volume it catalogs, and tells
   volumes apart by what Windows reports (8.5). The cases a marker would solve, a
   reformatted card and a drive moved between machines, are known gaps; an opt-in marker
   stays a candidate for later and would need the owner's yes, since it bends "never write
   to user media".
5. ~~**Engine lifetime.**~~ **Decided in sprint 9 for v0.1:** the engine stops with the
   app. Indexing carries on from where it was at the next launch (the pipeline is
   resumable). Indexing with the window closed (tray, startup task) is vNext; it would mean
   an engine that outlives its supervisor and a token that outlives a launch.
6. ~~**x64 as a supported product target** or only a development convenience.~~ **Settled
   for v0.1 by what was built (recorded in sprint 13):** x64 is built and tested in CI and
   gets an installer, with the CPU backend only. Every measurement in this document is
   from a Snapdragon X2 Elite; nothing has been measured on an x64 machine, and the
   release notes say so. The same holds for v0.2: the project has no Intel or AMD PC, so
   the release notes go on saying it is untested there. Whether x64 gets an accelerator of its own is the pluggable
   backend question (8.2), not this one.
7. ~~**One model version across backends.**~~ **Decided 2026-12-27 (sprint 8):** vectors
   made by the NPU and by the CPU from the same model files are stored under one model id
   and version, although they are not bit-identical. This is the stated exception to "vectors
   that change need a new id or version", and it rests on a measurement, not on principle:
   `CrossBackendRecallTests` (8.2) fails if the two drift apart. That test needs an NPU and
   the model, so CI cannot run it; it is run on the reference machine before a change to a
   backend, the runtime or the model is merged. **Closed in v0.2:** a manifest could
   name different files for two backends, or reuse an id and version with other files, and
   mix vectors the test never compared. A model's identity is now its id, its version and a
   SHA-256 over its image encoder files and input size (`ModelFingerprint`). Other files make
   another model: the photos are embedded again, the Engine page says why until the last one
   is done (also after a restart), and the old
   vectors are kept in case the old files return. Only the image encoder counts, because
   only it makes stored vectors; changing the text encoder alone embeds nothing again, and
   whether the two halves belong together is the manifest's to get right. The files are
   hashed at the first start with a model and again only when they change, before the engine
   answers: 370 MB, about 1.2 s on the X2 Elite with the file in the OS cache.
   A catalog from v0.1
   takes the files found at its first start as the ones it was made with, so upgrading
   embeds nothing again.
8. ~~**How v0.1 is installed.**~~ **Decided in sprint 9, changed in sprint 12:** an MSI per
   architecture (`NeonSift-<version>-arm64.msi`, `-x64.msi`), made by
   `scripts/build-installer.ps1` with the WiX Toolset from the folder that
   `scripts/publish-app.ps1` builds. It installs for one person without an administrator:
   files in `%LOCALAPPDATA%\Programs\NeonSift`, a Start menu shortcut, an entry under
   Installed apps to remove it, and a later version replaces an earlier one. Removing it
   leaves the catalog, thumbnails and model in `%LOCALAPPDATA%\NeonSift`; the user guide
   says how to delete them. Nothing has to be installed first (the app carries .NET and the
   Windows App SDK; WebView2 is part of Windows 11).
   * **Why not MSIX:** it must be signed to install at all, and there is no certificate; a
     self-signed one means asking people to trust a certificate by hand, which is worse
     than a warning. So there is still no package identity, and the drive notification that
     wants one stays unproven.
   * **Not signed.** Windows SmartScreen warns on a downloaded MSI from an unknown
     publisher; the guide says so. The release carries SHA-256 sums. Signing needs a
     certificate the owner buys or is given, and is carried past v0.1.
   * **Checked in sprint 12, X2 Elite:** the arm64 MSI is 150 MB for a 558 MB folder of 634
     files; unpacked with `msiexec /a` it holds every file, and the unpacked app starts,
     starts its engine and stops it. The owner then installed it on a clean
     machine as a fresh user (28 December 2026). An upgrade over v0.1 and a removal were tried
     for v0.2 (11.14). **No record of a check:** the x64 MSI on an Intel or AMD PC (CI
     builds it).
   * **The firewall:** turning on access from other devices makes Windows ask, once, whether
     NeonSift may be reached on private networks; saying no leaves the phone unable to
     connect, and the guide says where to change the answer. From v0.2 the Devices screen
     reads the firewall and offers the rule itself; see "Windows Firewall on the Devices
     screen".
   * **The Android app** is not on the v0.1 release: an APK people install has to be signed
     with a key that is kept safe and used for every later version, and that key does not
     exist yet. It is built from source (`dotnet build src/NeonSift.Maui -c Release`); a Release build is what was tried on the phone in sprint 11, on
     Android 17 only. **From v0.2 it is on the release**, as `NeonSift-<version>.apk`.
     The owner made the key on 31 December 2026 and keeps it; the repository's secrets hold
     a copy (`ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`)
     and the repository itself holds none of it. `release.yml` builds the app in Release,
     signs it, and adds it and its SHA-256 sum to the draft; run by hand with a tag, it
     adds the app to a release that tag already has. Android's own version number comes
     from `NeonSiftVersion` (0.2.0 is 200), so a later version installs over an earlier
     one. Losing the key means no installed copy can be updated: every phone would
     uninstall and pair again. The app is in no store. Checked on the X2 Elite with a
     throwaway key made for the check: the signed APK verifies (`apksigner verify`) and
     says version 0.2.0, number 200; the workflow itself first runs after it is merged.
   * **The version** is set once, `NeonSiftVersion` in `Directory.Build.props`; the engine,
     both apps and the installer read it. `release.yml` runs on a `v*` tag, checks the tag
     against it, builds both installers and leaves a draft release for a person to publish.
9. ~~**How the search model reaches a clean machine.**~~ **Decided in sprint 12 for v0.1:** by
   hand. Nothing downloads it. A download would be the first thing NeonSift ever fetched,
   and doing that properly (asking first, resuming, checking every file against a hash the
   manifest does not carry yet, and being sure the export's terms allow fetching it from
   where it would come from) is more than v0.1 needs. **Engine** says the model is missing,
   which file, and links to the steps in the user guide; the engine picks the model up at
   its next start. The steps need Python and a command line, which is the weakest part of
   v0.1 for someone who only installs it. A download with the person's yes is carried past
   v0.1. **Changed 2026-12-28 (sprint 15):** v0.1 waits for it. The engine downloads the
   model when the person at the computer asks, as section 8.2 describes under "How the
   search model is obtained"; adding it by hand still works.
10. **Carried past v0.1**, each known and none losing data, leaking beyond the machine or
   stopping a run:
   * From the reviews of #68 and #74: ~~a model's identity is its id and version, not its
     files~~ (closed in v0.2, decision 7). ~~A search does not re-run as more photos become
     searchable.~~ (It is offered again since v0.3.1, #281, 9.) That a search is not in the address bar is how a browser page behaves, and is not a
     defect (owner, 2027-01-01); in the meantime `SearchAddress` puts it there (9). ~~An idle encoder is never unloaded.~~ (It is since v0.3.1, #283, 8.2.) The embed stage runs two photos at a time on the
     NPU as on the CPU. No CPU fallback once an NPU session that loaded later fails
     (intended, 8.2). The NPU cache is pruned as if one engine owns the data folder. ~~A scan
     request that arrives while a run is in progress has no test of its own~~ (it has one
     since v0.3.1, #284).
   * Fixed in sprint 13, after the list above was written: *Find similar photos* is offered
     only for a photo that has been embedded (`AssetInfo.IsSearchable`), and the search index
     lets go of vectors no photo uses once they are a quarter of it, reading afresh at the
     next change.
   * Formats never tried because the project has no sample of them: AVIF, HEIC from more
     than one camera, RAW other than Panasonic RW2 (#21). They go through the same Windows
     codecs as the ones tried; the user guide says a format may need a codec.
   * Measurements: ~~recall on a labeled set~~ (done for v0.2, 5.2); the Snapdragon X Elite; heat and battery
     behavior seen live; and the list at the end of the sprint 12 measurements in 5.2.
   * Never tried: typing the address, port and code by hand on a real phone (component
     tests only); the drive notification with a real drive; the `app` resource started
     from the Aspire dashboard after sprint 11; Android 8 to 16.
   * ~~Qualcomm's AI Stack License covers the NPU libraries the app carries.~~ Since sprint
     15 the app carries none of them (decision 3). What it does carry under proprietary
     terms is Microsoft's: the Windows App SDK and the Windows ML runtime. Their terms put
     conditions on whoever distributes (among them an indemnity to Microsoft and binding
     end users to terms at least as protective). Publishing a release is accepting those,
     which is the owner's decision and the reason the release workflow stops at a draft.
11. **Scope of v0.2. Decided 2026-12-29** (the owner):
   * Duplicates are files with identical contents, nothing looser.
   * NeonSift does not delete or move duplicates; it offers **Show in Explorer**. Principle 2
     stands as written.
   * A paired device can view albums and tags and not change them. The endpoints that change them stay
     off the list in `TokenGate.DeviceMay` (6.3).
   * Folders, Devices, Engine and About move under Settings.
12. **Where the map comes from. Decided 2027-01-01** (the owner), after a trial (`spikes/Map`,
   #177, with the measurements): pictures from OpenStreetMap's server, fetched while the map is used.
   * *Off until turned on.* Until the person at the computer says yes, no request is made. The
     question says first what is sent and to whom: the computer's internet address, NeonSift's
     name with a link to its project page, and which tiles, which tells roughly where the person looks, and at a close zoom which
     street; and that going to where a photo was taken asks for the map around that place. Never a photo, an exact position or a count. The map opens on the world and not on the
     photos, so that turning it on does not by itself tell where they were taken. *Photos near here* (section 9)
     does go to such a place, so the question says so (the owner, 2027-01-01), and whoever said yes before it did is asked again.
   * *The engine fetches and keeps the tiles*, and the Windows app, browsers and phones ask only
     the engine. So there is one switch and one store, a phone needs no internet access, and a map
     file on the disk could take the server's place later with no change to a screen.
   * *By the server's rules*
     ([policy](https://operations.osmfoundation.org/policies/tiles/), read 2027-01-01): visible
     credit, a User-Agent that names the app, tiles kept as long as the answer says, nothing
     fetched ahead, no offline download. It promises no availability and may block an app
     without notice.
   * *What draws it.* On Windows a WinUI 3 control of NeonSift's own, compiled ahead of time; in
     `NeonSift.UI`, for browsers and Android, Leaflet (BSD-2-Clause), shipped with the app and not
     loaded from the network. Not MAUI: the Windows app left it (11.14), and a MAUI map would
     serve Android alone. Not XAML Map Control: its author does not intend to support Native AOT.
   * *With no pictures* (off, offline, blocked) the markers stay where they are on plain ground,
     and the screen says why. Built so in the Windows app (section 9). Plain ground gets no outline of
     the world in v0.3 (#257): it would help at the farthest zooms only, and needs coastline data that
     the app does not have.
   * *Why not a map file downloaded once.* It reveals nothing, but one with streets is about
     120 GB for the world, one with less detail still has to be hosted by somebody, and drawing
     it on Windows was the unproven part. It stays possible, as above.
   * *Fetching for paired devices is fine*, as long as OpenStreetMap's credit shows on the map. The
     policy was not seen to say, so the owner asked on OpenStreetMap's developer Discord and had
     this answer on 2027-01-01 (#238). It is an informal answer and changes none of the rules
     above. So the credit is in view on every map, the phone's and the browser's too.
   * *If NeonSift is blocked*, the person at the computer can name another server (#237, decided by
     the owner 2027-01-01), and is asked again, about that one. NeonSift has no address of its own to look
     for a new one at: that would let whoever holds it send everybody's requests elsewhere. What it
     costs: each person has to make the change themselves, with an address they find.
   * *Not tried:* the Android app, a real touch screen or touchpad, Narrator, high contrast,
     x64, a real library's positions.
13. **Which face model. Open; to be settled by a spike before v0.5** (v0.4 until 2027-01-01, 5.3). It needs a detector and
   a recognizer whose weights, not only whose code, are under terms that allow
   redistribution and any use; many published face models are for research only. It must run
   on the CPU and, where there is one, the NPU, and be measured on photos of people who agreed
   to it. Such photos, and any face data, never go in the repository.
14. **What the Windows app is built with. Decided 2026-12-29** (the owner), after a trial
   (`spikes/WinUi`): WinUI 3 without MAUI, compiled ahead of time, in v0.2 and before the
   screens for duplicates, albums and tags.
   * *Who gets what.* Windows is the full app, and the only place where photos are organized.
     Phones and browsers keep `NeonSift.UI` as it is, filters included, and gain only viewing
     albums and tags, and the map (v0.3). MAUI stays for Android (iOS later).
   * *Why.* On the X2 Elite, on battery, with 100,000 **synthetic** photos and the same engine:
     photos on screen 24 to 30 ms after a jump, against 78 to 99 in today's app; 2 to 3% of the
     view blank in a fast scroll, against 54 to 56%; about 110 MB of private memory after
     scrolling, against about 1,180. Dragging photos to Explorer and a folder tree come with
     Windows' own controls.
   * *What it costs.* A second set of screens to keep. In a slow scroll today's app is as good
     or a little better, and its frames are steadier. Select all took over 4 s with the
     control's own way of doing it. The filters (F2.9), the search header (F2.10) and Settings
     (F2.16), already built for `NeonSift.UI`, are the first to be built a second time, and the
     map (F2.4) will be built twice too.
   * *What the numbers do not show.* The scroll was set by code, not by a wheel, a touch pad or
     the scroll bar. Today's grid was not tuned first (more rows ahead of the view, a limit on
     the pictures kept). Part of the memory gap is how many pictures each keeps: the trial
     keeps 300, and the web view keeps more on a machine with 64 GB. Compiling ahead of time
     and WinUI were tried together, so what each brings is not known, nor what trimming would
     do for today's app. After launch the trial used more graphics memory (193 to 201 MB,
     against 128 to 129).
   * *Not tried:* a real screen reader, keyboard only, text size and display scaling, high
     contrast, x64, installing it.
   * *Open, to be settled before the switch:*
     * who tests it with Narrator and with the keyboard only;
     * the same measurements with scrolling by hand, and on an x64 laptop;
     * whether the switch needs a speed target of its own, beside doing all that today's app does;
     * how the Windows App SDK is carried and kept patched, and who follows its releases. The
       trial carries it in the app's folder;
     * the upgrade. The installer is an MSI that replaces the version before it, and the plan
       is to keep it, not to move to MSIX. That v0.1 upgrades with nothing lost was tried at
       the switch (below).
   * *Learned from the trial, for the app itself:*
     * `NeonSift.EngineHost` and `NeonSift.Client` served a second front end unchanged;
     * a page or a picture that fails to load is tried again for as long as something on screen
       waits for it, and no longer once the window closes;
     * publishing needs `EnableMsixTooling` even without a package, or no window opens and the
       build says nothing;
     * the app references the WinUI package and not the whole Windows App SDK, which leaves out
       its AI libraries;
     * the engine does not say yet which folders have folders in them, nor give the paths of
       many photos in one request. The tree wants the first, dragging and albums the second.
   * *Until the switch.* Today's app stays, and is what is built and installed, until the new
     one does all that it does. v0.2 does not ship before that.
   * *The switch (#193).* `NeonSift.Windows` is what `scripts/publish-app.ps1` publishes and
     the installer installs; the web view left the Windows app, and `NeonSift.Maui` builds for
     Android only and is out of the solution. The version became 0.2.0, which is what lets
     the installer take v0.1's place.
     * The two apps were compared screen by screen from their source. What the new one
       lacked was added: the search, filters and folder stay across an engine restart, the
       empty library has an **Add a folder** button, a search with no model has **See what
       the engine needs**, the Engine part links to the guide on adding the model, and **Find
       similar photos** is offered only for a photo that can be compared.
     * Known differences, left: Back and Forward do not cover Settings; no layout for a
       narrow window; dates are picked and not typed; the green, amber and coral of states
       and of the remove buttons; error text says where the log is and not the technical
       reason.
     * The published folder went from about 558 MB to 131 MB on ARM64, and the installer
       from about 150 MB to 34 MB (X2 Elite).
     * The data folder is used as it was: the same catalog, settings file, certificate and
       pairings, read by the same engine. The old web view's profile is removed (6.4).
     * *Known and left for after the switch* (from the reviews of #197, #198, #200 and #201):
       * the thumbnails are not behind an interface, and pictures are decoded at their full
         size, not at the size they are drawn (`Pictures`);
       * `LibraryPage` has `async void` handlers with no catch-all (`OnContent`);
       * a request the engine answers with "not found" is tried again like one it did not
         answer (`Retries.IsPassing`);
       * a folder or device whose removal finds nothing to remove: the list is asked for
         again, and the row is not said to be gone;
       * a folder added twice is the folder that was there; a folder inside a watched one is
         an entry of its own, and removing one keeps the photos the other covers. Neither is
         said on the Folders part;
       * some of what the screens decide is still in code-behind and is not tested: which
         page takes a search up after an engine restart, and going to Settings from a message.
     * *The upgrade, tried 2026-12-30* on the X2 Elite (ARM64): the v0.1 installer from the
       release page, a catalog of 145 photos made by v0.1's own engine with a device paired
       through its API, then a 0.2.0 installer built from this branch, installed silently
       (`msiexec /qn /norestart`), once with v0.1 running and once with it closed. Both
       times: exit code 0, one entry under Installed apps and one Start menu shortcut, both
       0.2.0; nothing of v0.1 left in the program folder (247 files where v0.1 had 631); the
       folder, its 145 photos and the paired device still there, asked of the new engine and
       seen in the new window; `webview` removed at the first start and said in `app.log`.
       With v0.1 running, Windows Installer closed the app and its engine by itself and
       asked for no restart. Installing v0.1 over 0.2.0 is refused, and uninstalling 0.2.0
       leaves the data folder. The data folder was a test folder named by
       `Engine__DataDirectory`, not the default one: v0.1 refuses a catalog a newer engine
       has opened, as the owner's had been.
     * *The owner's trial, reported 2026-12-31 (#179):* the owner installed 0.2.0 over v0.1
       and removed it, and reported that each line of the issue held: the catalog,
       thumbnails, search model, paired devices and settings were kept; the start after the
       upgrade said what it was doing; removal left the data folder and nothing else; and
       the release notes say the x64 installer is untested on an Intel or AMD PC. What is
       written here is that report and no more: which installer was used (the one built on
       the machine or the one CI built), the machine and the Windows account, and how long
       the first start took were not given. On the 100,000-photo catalog the first start of
       0.2.0 answers after 7.3 s (5.2).
     * *Not tried yet, or not reported:* what the installer asks when opened by hand over a
       running v0.1; a phone connecting again after the upgrade with the token it had; an
       upgrade with access from other devices turned on; the installer CI builds; x64. Narrator,
       high contrast, text size and keyboard only by a person. The questions above under
       "to be settled before the switch" are still the owner's.
   * It leaves the map (11.12) without a web view on Windows, so the map there is a control of
     NeonSift's own.
15. **Photos from a paired phone (v0.4). Partly decided 2027-01-01** (the owner), in a first
   talk; nothing is built and there are no issues yet. Until there are, this is the source of
   truth. Three kinds of statement are kept apart below: *decided* is the owner's, *proposed*
   is a design that was talked through and not yet agreed line by line, and *open* is to be
   settled in the detailed design. The features are F2.21 to F2.28 in 5.3.
   * **Decided: what it is.**
     * *A copy, one way, from the phone to the computer.* Neither side follows the other
       afterwards. A photo deleted on the phone, or a phone that is no longer paired, leaves the
       copy where it is, and cataloged if it was. A photo deleted from the sync folder leaves
       the one on the phone alone.
     * *Two ways to copy, and both are in v0.4.* The person selects photos on the phone and copies
       them; and a setting on the phone, off until turned on, copies new photos without their
       being chosen.
     * *Photos only.* Videos may follow when NeonSift catalogs them.
     * *On the home network only*, over the connection the phone is paired with (6.3). Nothing
       goes by way of the internet or of anybody's server.
     * *Which photos on the phone.* The person picks the sources that are copied from (the camera,
       screenshots, what other apps saved), on the phone.
   * **Decided: the sync folder.**
     * *One for each paired device*, called the paired device's sync folder. It is set on the
       Windows computer and nowhere else: in **Settings**, **Devices**, each device's row has a
       button that opens a folder picker. Not from the phone, not from a browser.
     * *It may be anywhere the computer can write:* a disk in the computer, an attached drive, a
       network device.
     * *No two devices share one.*
     * *The folder is the permission.* A device that has none can send nothing. Setting it is how the
       person at the computer allows that device to copy, and taking it away is how they stop it. This
       is the first thing a paired device may change on the computer; everything else it may do is
       still to look (11.14, "Who gets what").
     * *The phone never names a path.* It sends a photo and the photo's name. Where that goes is the
       computer's to say, and the name is cleaned there. The rule that no endpoint takes a file path
       from a client stands.
     * *Flat.* No folders by date inside it, for now.
     * *It is not by that alone a folder NeonSift catalogs.* Copying puts files in it. For them to be
       in **Photos**, the folder has to be under **Folders** as well. A checkbox where the folder is
       set, to catalog what is copied, is wanted; and the rule may later be made simpler, so that a sync
       folder is always cataloged. *Open:* what exactly the checkbox does, and what is said when a
       sync folder is not cataloged, since its photos are then nowhere in NeonSift.
   * **Decided: what NeonSift may write.** Until now it has written to no folder of photos (principle 2;
     11.4 for volumes). From v0.4 it writes into a sync folder, and only this: new files. It never
     replaces a file, changes one or deletes one there. A photo whose name is taken by another photo
     gets a name of its own. `REVIEW.md` says today that writing into a photo folder is a finding; it is
     reworded in the change that first writes one, not before.
   * **Decided: a folder that is away.**
     * *Photos are always received into a holding place first*, in NeonSift's data folder on the
       computer, and moved to the sync folder from there. So a phone that is at home and charging
       tonight copies tonight, whether or not the network drive is on. Pausing until the folder is back
       was the other way, and was not chosen: the times Android lets an app work in the background are
       few, and a file has to be whole and checked before it shows in the sync folder in any case.
     * *What waits is said:* the Windows app shows, for each device, how many photos and how much data
       wait to be moved.
     * *What waits is not cataloged.* A photo is in NeonSift, if at all, once it is in its folder.
     * *Proposed:* copying stops only when the computer's own disk is short of room, by a floor of free
       space and not by a cap on what is held. The move is: copy into the sync folder under a name that
       marks it as unfinished, check it there against its hash, give it its name, and only then let go
       of the held copy; so a drive pulled at any point loses nothing and leaves nothing half
       written under a photo's name.
   * **Decided: a device that is removed.** Its folder and its photos stay. The folders that were set
     for copying can still be seen afterwards. *Open:* where that list is, whether an entry can be taken
     off it (which would delete no file), and what becomes of photos still held for a device when it is
     removed.
   * **Decided: a photo that is already here** is skipped, and the person is told: each device's row in
     **Devices** has a status (F2.27). *Open:* what "already here" is measured against; see the rules
     below.
   * **Which photos are copied, and when. The center of the detailed design, and not settled.** The
     owner: the rules have to be clear to us and to the person using it before anything is built.
     * *Decided so far.* Chosen photos are copied because they were chosen. New photos are those that
       came after the setting was turned on, "and maybe since the last synced photo". A photo that was
       copied as new and then deleted from the sync folder is not copied again.
     * *Proposed: copying new photos.* A photo counts once, when it appears in a source the person
       picked, after the setting was turned on. "Appears" is when Android added it to the phone and not
       when it was taken, or a picture that arrives in a message today with last year's date would never
       be copied. The phone remembers how far it has come and does not look back, which is what keeps a
       photo deleted on the computer from coming again.
     * *Proposed: copying chosen photos.* Copied, unless the same content was received from this device
       before or is already in the library; then skipped, and the phone says so.
     * *Proposed: the computer keeps a record too*, for each device, of what it has received, by the
       hash of the content (`ContentHash`, as for identical files, 8.5). The phone's own memory is not
       enough: the app reinstalled or its data cleared forgets how far it came, and everything would be
       copied again; a copy that was interrupted has to go on where it stopped; and "already here"
       cannot be asked of the catalog when the sync folder is not cataloged. The owner has not agreed to
       the record as such, only that the rules may need it.
     * *Open.*
       1. A photo deleted from the sync folder and then chosen by hand again: copied, because it was
          asked for, or skipped as received before?
       2. A photo edited on the phone after it was copied is other content. Is it a new photo?
       3. The setting turned off and on again: are the photos of the time between copied?
       4. "Already here": received from this device before, in this device's sync folder now, anywhere
          in the catalog, or any of these?
       5. Is the first use of "copy new photos" only what comes from then on, or is there a way to ask
          for everything on the phone that was never copied?
   * **Proposed: how it is sent**, so that it can be relied on. None of it is decided.
     * *Asked before sent.* The phone names what it has by hash, and the computer answers which it
       wants. A try that is made again sends nothing twice.
     * *One photo to a request, and one that can go on.* A connection that drops continues at the byte it
       stopped at.
     * *Checked, then shown.* The computer checks the hash of what it received before the photo leaves
       the holding place.
     * *The file as it is.* Not made smaller, not written again; its name and the time it was taken
       are kept.
     * *With its position.* Android gives an app a photo with the position taken out unless the app has
       asked for the right to it (`ACCESS_MEDIA_LOCATION`) and reads the original. Without that the map
       (v0.3) gets nothing from copied photos. The right is asked for when copying is first used, with
       the reason.
     * *Within what Android allows.* Long work in the background is limited, more so from Android 14 on.
       New photos are copied in short runs, on Wi-Fi, by Android's own scheduler for such work, and the
       person can say that it waits for the charger. Where the person gave the app only some of their
       photos, the app says that it sees only those.
     * *In the engine* it is an endpoint that takes a stream, on the listener paired devices already use,
       for a device that has a sync folder and for no other; with a limit on the size of one photo, and
       only the kinds of file the engine reads (8.4).
   * **Also talked of, and not in v0.4.**
     * *The computer fetches over a cable*, with Windows' own import (`Windows.Media.Import`): nothing
       to build on the phone, and the same would read a camera's card. Whether it works compiled ahead
       of time is not known. A spike, if copying over the network proves less dependable than hoped.
     * *Somebody else's sync into a cataloged folder* (Syncthing, OneDrive's camera upload) works
       today, since NeonSift catalogs what appears in a folder. It is worth a paragraph in the user
       guide whatever is built; OneDrive's goes by way of Microsoft's servers, which the guide would
       have to say.
   * **Spikes before the work is cut into issues.** Copying in the background from the MAUI app on a
     current Android, with the app closed and the phone locked; and the endpoint in the engine as it
     is published, with a large file and a connection cut in the middle.

### 12. What changed from v1.0 and why

| Area | v1.0 | v1.1 | Reason |
|---|---|---|---|
| IPC | gRPC over named pipe | HTTP + JSON + SSE | Thumbnails need HTTP for `<img>`; mobile and web need the network anyway; one protocol. |
| Mobile | Not covered | MAUI Android/iOS companion | Requested. Forces the HTTP decision and the security model. |
| Aspire | Not covered | AppHost + ServiceDefaults for the dev loop | Requested. Explicitly scoped to development, with the MAUI supervisor for production. |
| Inference | QNN called directly | `IEmbeddingBackend` with QNN and CPU implementations | Requested pluggability for NVIDIA and others; CPU backend lets contributors and CI run without a Snapdragon. |
| NPU fallback | CPU fallback always disabled | Strict mode for tests, graceful fallback for users | A hard failure on an unsupported op or old driver should not make the app unusable. |
| Vector format | Scan FP16 `Half` directly | Store FP16, scan FP32 | `TensorPrimitives` does not SIMD-vectorize `Half`; scanning it would be scalar. |
| Search latency | "Sub-millisecond" and "< 5 ms" | p95 < 10 ms scan, < 100 ms end-to-end, benchmark-gated | The two original numbers disagreed; text encoding dominates the end-to-end time. |
| CPU features | NEON and SME | NEON (AVX2 on x64) | .NET does not expose SME; nothing in the design needs it. |
| Thumbnails | "WIC backed by Adreno GPU" | WIC, CPU decode, embedded RAW previews | WIC decode is largely CPU; codec availability varies. GPU RAW preview stays in the roadmap. |
| Union syntax | `union X(Type Name, …)` with struct cases | `union X(TypeA, TypeB, …)` with record classes | Matches the shipped C# 15 syntax; struct cases would box. |
| JSON context | `typeof(List)` | Concrete response types | The original would not compile. |
| Schema | Embedding BLOB inside `Assets`; hardware serial as volume key | `Embeddings` keyed by (content hash, model); own volume GUID; pipeline state; size+mtime | Faster browse queries, no re-embedding of duplicates, model upgrades without downtime, resumable ingestion. |
| Hashing | BLAKE3 or XxHash128 | XxHash128 | In-box, fast, no native dependency; cryptographic strength not needed. |
| Similarity threshold | `MinSimilarity = 0.22` in the request | Default comes from the model manifest | The right value depends on the model. |
| Windows app | MAUI Blazor Hybrid | WinUI 3 from v0.2; MAUI for phones | Trial with 100,000 photos: quicker jumps, far less memory, few blanks in a fast scroll. The price is a second set of screens (11.14). |
| Projects | `NeonSift.Shared` | `NeonSift.UI` + `NeonSift.Client`; unit-test projects added | Clearer names; UI is isolated from transport; tests were missing. |
| Milestones | NPU in sprint 3, UI in sprint 4 | Browse first, CPU search second, NPU third | A usable slice sooner; hardware risk off the critical path. |
| Hardware specs | Detailed X2 Elite spec sheet | Capability tiers | Spec numbers were not design inputs and included details we could not verify. |
| Embedding size | 512-d assumed | 768-d (SigLIP2 base) | Spike #26 chose the model; memory tables updated. |
| Volume matching | GUID path first, then serial + label + size | GUID path and serial together, then serial + label + size | A GUID path belongs to the reader slot, so two cards in one reader share it (sprint 3). |
| Metadata reader | Managed EXIF/TIFF parser | WIC metadata query reader | Same decode, covers HEIF and RAW containers, and no second parser to harden (sprint 4). |
| Capture time | `CapturedAtUtc` | `CapturedAt` (camera wall-clock) + offset minutes | Many files record no time zone, and one camera can record it in JPEGs but not in raw files; wall-clock time sorts them together (sprint 4). |
| Embedding source | The original file | The cached 1600 px preview | One read of each original in its life; unplugged drives still get embedded; measured cosine 0.9993 against the original (sprint 6). |
| Embedding failures | Asset marked failed | Asset stays browsable; reason kept beside its state | A photo you can see should not disappear from browse because a model could not read it (sprint 6). |
| Browse paging | Cursor | Position (`skip`/`take`) over an index in display order | A scroll bar jumps to any position; a cursor can only go to the next page (sprint 5). |
| Security | Not covered | Loopback default, opt-in LAN with pairing | A LAN-reachable photo library needs an explicit model. |
