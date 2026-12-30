# WinUI 3 for the Windows app

**Question.** Should NeonSift for Windows be a WinUI 3 app instead of MAUI with a web view?

**Answer.** It works, Native AOT included, and it is clearly better at the photo grid: less
memory, quicker jumps and hardly any blank photos in a fast scroll. In a slow scroll today's app
is as good or a little better, and its frames are steadier. The price is a second set of screens beside `NeonSift.UI`, which phones and browsers need.

## What was built

One window on the real engine: a folder tree that loads a level at a time, a grid over the whole
catalog, a viewer with zoom, multi-select, a right-click menu and dragging photos out. It uses
`NeonSift.Client`, `NeonSift.Contracts` and `NeonSift.EngineHost` unchanged. There is no search,
filter list or settings.

## Measured

2026-12-29, Snapdragon X2 Elite, on battery, a catalog of 100,000 synthetic photos, the same
native engine for both (CPU backend). `measure_both.py`, three rounds alternating the apps, both
with the same room for photos (four across). The ranges are over the rounds.

| | WinUI, Native AOT | Today: MAUI and WebView2 |
|---|---|---|
| Launch until the first photos are drawn | 0.4 to 0.5 s | 0.7 to 0.8 s |
| Jump to anywhere until all photos in view are drawn, median | 24 to 30 ms | 78 to 99 ms |
| The same, slowest of 30 | 38 to 108 ms | 141 to 170 ms |
| Blank while scrolling 1,500 units a second | 0.7% | 0.0 to 0.1% |
| Blank at 6,000 | 0.4 to 0.7% | 3.1 to 6.0% |
| Blank at 20,000 | 2.2 to 2.8% | 54 to 56% |
| Frames a second in those scrolls | 56 to 59 | 60 |
| Slowest 1% of frames | 33 to 49 ms | 22 to 32 ms |
| Private memory after launch | 105 to 126 MB | 300 to 304 MB |
| Private memory after scrolling | 111 to 113 MB | 1,171 to 1,179 MB |
| Graphics memory after launch | 193 to 201 MB | 128 to 129 MB |
| Graphics memory after scrolling | 94 to 110 MB | 745 to 754 MB |
| App folder without the engine | 74 MB | 278 MB |

"Blank" is the part of the view with no photo drawn, averaged over the frames, out of what photos
cover when none is missing. That whole is worked out from the layout. It was first taken from what
was drawn when the scroll began, which a review of this branch found could hide missing photos.
At rest the two halves give 100.0% and 100.2% covered. With one request in seven made to fail, the
trial's half reported 11 to 25% blank, so it does see them.

Read with care:

* The web view keeps pictures it has shown because this machine has memory to spare (64 GB), and
  may give some back when Windows runs short. That was not tried. The trial keeps 300.
* Graphics memory may overlap private memory, so the two are not to be added.
* Today's app does more than the trial, and it was measured through its debugging port.
* The trial is slightly behind on frames. Why was not looked into.

## Found on the way

* **Publishing needs `EnableMsixTooling`,** even unpackaged. Without it the compiled XAML and the
  resource index are left out, the build says nothing, and no window opens.
* **Native AOT gave no trimming warnings**, once a collection expression passed to an
  `IReadOnlyList` was given a real type (CsWinRT1032).
* **Reference the WinUI package, not all of the Windows App SDK**: that leaves out its AI libraries.
* **Select all takes 4.3 to 4.8 s at 100,000 photos** and holds the window meanwhile. It is
  `ItemsView`'s own time: a second go costs the same. A real app needs its own "all" state, or
  `GridView`, which selects in ranges. A folder of a few hundred is not affected.
* **There is no rubber-band selection** in `ItemsView`; it would be ours to build. Neither is there
  a divider to drag (`Divider.cs` here; the Community Toolkit has one).
* **Whatever fails to load has to be tried again by the cell that shows it.** A page or a picture
  that failed once stayed blank until the photo was scrolled away and back. Both are now tried
  again, after 1 s and then up to 15, for as long as a cell waits. `--fail-every 7` makes every
  seventh request fail: before, the grid kept its holes; now every photo arrives.
* **A folder with nothing inside still shows an arrow** until it is opened: the engine does not say
  which folders have folders in them.
* **A drag asks for each photo's path by itself**, about 5 ms a photo, so it stops at 200. Albums
  will want one request for many.

## Not tried

* Ctrl and Shift clicks by hand; selecting and opening were tried through accessibility. Dragging
  photos out was tried by the owner and works.
* x64, mains power, touch, high contrast, a real screen reader, a map.

## Run it

It has no default data folder on purpose, since it would upgrade the catalog it opens. Give it a
copy:

```powershell
dotnet publish spikes/WinUi -c Release -o artifacts/winui-trial
artifacts/winui-trial/NeonSiftTrial.exe --data <copy of a data folder> --engine <NeonSift.Engine.exe>
```
