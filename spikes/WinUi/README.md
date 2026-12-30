# WinUI 3 for the Windows app

**Question.** Should NeonSift for Windows be a WinUI 3 app instead of MAUI with a web view?

**Answer.** It works, Native AOT included, and it is clearly better at the photo grid: less
memory, quicker jumps and hardly any blank photos in a fast scroll. It is not smoother frame by
frame. The price is a second set of screens beside `NeonSift.UI`, which phones and browsers need.

## What was built

One window on the real engine: a folder tree that loads a level at a time, a grid over the whole
catalog, a viewer with zoom, multi-select, a right-click menu and dragging photos out. It uses
`NeonSift.Client`, `NeonSift.Contracts` and `NeonSift.EngineHost` unchanged. There is no search,
filter list or settings.

## Measured

2026-12-29, Snapdragon X2 Elite, on battery, a catalog of 100,000 synthetic photos, the same
native engine for both (CPU backend). `measure_both.py`, alternating the apps: the range of five
rounds for launch and memory, and of the last two for the rest, where both had the same room for
photos (four across).

| | WinUI, Native AOT | Today: MAUI and WebView2 |
|---|---|---|
| Launch until the first photos are drawn | 0.4 to 0.7 s | 0.8 to 1.1 s |
| Jump to anywhere until all photos in view are drawn, median | 27 ms | 75 to 84 ms |
| The same, slowest of 30 | 40 to 45 ms | 147 to 161 ms |
| Blank while scrolling 1,500 / 6,000 / 20,000 units a second | 1% / 1% / 2% | 2% / 3 to 7% / 59% |
| Frames a second in those scrolls | 55 to 59 | 59 to 60 |
| Slowest 1% of frames | 30 to 57 ms | 22 to 45 ms |
| Private memory after launch | 108 to 118 MB | 298 to 302 MB |
| Private memory after scrolling | 110 to 161 MB | 1,114 to 1,194 MB |
| Graphics memory after launch | 181 to 204 MB | 128 to 129 MB |
| Graphics memory after scrolling | 90 to 144 MB | 739 to 751 MB |
| App folder without the engine | 74 MB | 278 MB |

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
* **Select all takes 4.6 to 4.9 s at 100,000 photos** and holds the window meanwhile. It is
  `ItemsView`'s own time: a second go costs the same. A real app needs its own "all" state, or
  `GridView`, which selects in ranges. A folder of a few hundred is not affected.
* **There is no rubber-band selection** in `ItemsView`; it would be ours to build. Neither is there
  a divider to drag (`Divider.cs` here; the Community Toolkit has one).
* **A folder with nothing inside still shows an arrow** until it is opened: the engine does not say
  which folders have folders in them.
* **A drag asks for each photo's path by itself**, about 5 ms a photo, so it stops at 200. Albums
  will want one request for many.

## Not tried

* Dragging to Explorer by hand, and Ctrl or Shift clicks: the file list a drag hands over was
  checked (50 of 50), and selecting and opening through accessibility.
* x64, mains power, touch, high contrast, a real screen reader, a map.

## Run it

It has no default data folder on purpose, since it would upgrade the catalog it opens. Give it a
copy:

```powershell
dotnet publish spikes/WinUi -c Release -o artifacts/winui-trial
artifacts/winui-trial/NeonSiftTrial.exe --data <copy of a data folder> --engine <NeonSift.Engine.exe>
```
