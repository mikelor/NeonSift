<p align="center"><img src="docs/brand/neonsift-social.jpg" alt="NeonSift: find any photo, on your own machine" width="720"></p>

# NeonSift: Local Photo Library

[![CI](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml/badge.svg)](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml)

Local-first semantic photo cataloging and instant vector search, built natively for Windows on ARM.

Point NeonSift at folders, external drives and camera cards. It catalogs everything and lets you
find photos by describing them, with all processing on your own machine. It is built first for
Snapdragon PCs and their NPU, with a pluggable inference layer so other accelerators can follow.

> **Status:** version 0.3.0, which adds the map, is the newest release; its installers are on the
> [releases page](https://github.com/mikelor/NeonSift/releases/latest). You can add folders, watch them being cataloged, and browse
> every photo in a grid that stays quick at 100,000 photos. Files that are moved or renamed are
> followed, photos on unplugged drives stay browsable, and folders on built-in disks are kept up
> to date while NeonSift is open. With the model installed, every
> photo is embedded (on the Snapdragon NPU once it is set up, otherwise on the CPU) and you
> can search by describing a picture in words, or ask for photos that look like one you have
> open. The same box finds photos by part of a file, folder, camera, tag or album name. Photos
> can be filtered, selected, put in albums and tagged; albums and tags can be written to a file
> to back up; identical files are listed; and a RAW file and its JPEG are one photo.
> A map shows where photos were taken, once you turn it on.
> To install and use it without building anything, read the [user guide](docs/USER_GUIDE.md).
> See the [design document](docs/ARCHITECTURE_AND_PDD.md) for the plan.

![The photo grid](docs/images/photos-grid.jpg)

![A search by description: the closest 120 of 99,900 photos](docs/images/photo-search.jpg)

![The map: thirteen photos of one place in the Alps spread out around it, joined to it by lines](docs/images/map-web.jpg)

[Watch the tour of the map](docs/images/map-tour.webp) (a moving picture of half a minute)

*Generated pictures, not anyone's photos. Map © [OpenStreetMap](https://www.openstreetmap.org/copyright) contributors.*

## What stays on your machine

Your photos, and everything NeonSift makes from them. It reads your photos where they are
and never changes, moves or uploads them. The catalog, the thumbnails and the search index
are files on your own disk. It has no account and no telemetry.

One feature, new in version 0.3, tells another server something while you use it: **the
map**. It is off until you turn it on at the computer itself. Its pictures then come from
OpenStreetMap's server, or one you choose, fetched as you look around. That server sees
your computer's internet address, the name NeonSift with a link to this project, and which
parts of the map are asked for, so roughly where you look, and close up which street.
Going to where a photo was taken asks for the map around that place. Your photos, their
exact positions and their number are never sent. Paired devices get the map from your
computer and ask nobody else.

NeonSift looks for a newer version of itself only if you say it
may, and installs nothing; the phone app asks only your own computer which version goes
with it. It downloads two things, each only when you
ask for it at the computer itself: the search model, and on a Snapdragon PC the NPU's
software, which Windows fetches. Neither download carries anything about your photos.
Other devices reach NeonSift only if you turn that on, only on your own network, and only
after you pair them. The links the app shows (to the guide, the source code, and the
licenses of those two downloads) open in your browser when you choose them. **About**, in
the app, lists everything NeonSift is built from and shows each license from inside the
app, with no request to anywhere.

## Prerequisites

- Windows 11 (ARM64 or x64)
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- [Aspire CLI](https://aspire.dev) 17 or later
- Only for the Android app: `dotnet workload install maui-android`, the Android SDK and a
  JDK. Nothing else needs a workload; the Android app is not in the solution
- To publish the engine as Native AOT: Visual Studio with the **Desktop development with C++**
  workload, plus the **C++ ARM64 build tools** component on ARM64 machines

## Run it

```powershell
aspire run
```

This starts the engine and the web host and opens the Aspire dashboard, where you can see both
resources, their logs, traces and metrics. Open the `web` resource to see the app.

The dashboard also lists `app`, the Windows app, which is not started with the rest: choose
its start button to open it on the same engine. Run by itself (`dotnet run --project
src/NeonSift.Windows`, or the published folder below) the app starts an engine of its own, keeps
it running, and stops it when the window closes; then the catalog is in
`%LOCALAPPDATA%\NeonSift`, apart from the development one. In the app, **Settings**, then
**Folders**, has a folder picker, and a photo's details have **Show in Explorer**.

In the web host, open **Settings**, **Folders**, type the path of a folder that holds photos
(for example `D:\Photos`) and choose **Add folder**. The strip along the bottom counts up as
the folder is scanned, and the photos appear under **Photos**, newest first. Select a photo to
see it larger with its details; the arrow keys move between photos.

Folders are added from the computer NeonSift runs on, because a folder is named by its path
there. HEIC, AVIF and camera RAW files need the matching Windows codec extensions; **Engine**
lists the formats this machine can decode.

### The search model

Photos become searchable once the embedding model is in place. It is not in this repository
or in the installers (1.4 GB). It is SigLIP2 base patch16-224 (Apache-2.0): the float ONNX
export from Qualcomm AI Hub (`qai-hub-models fetch siglip2 -r onnx -p float`) and
`tokenizer.model` from `google/siglip2-base-patch16-224` on Hugging Face.

The app offers to download it: a line on **Photos** the first time, and **Download the search
model** on **Engine**, which first says whose model it is, under what license, and where it
comes from. The engine then fetches the files from Qualcomm AI Hub's storage and from Hugging Face (which
hands its file over from its own content network), checks each against a SHA-256 fixed in the build, and puts them in its models folder. Only the
person at the engine's own computer can start that; nothing is fetched before they do.

Or put the files there yourself, in a `models` folder at the root of the repository, which
Git ignores:

```text
models/siglip2-float/siglip2-onnx-float/image_encoder_onnx/image_encoder.onnx  (+ image_encoder.data)
models/siglip2-float/siglip2-onnx-float/text_encoder_onnx/text_encoder.onnx    (+ text_encoder.data)
models/siglip2-tokenizer/tokenizer.model
```

Without them everything else works; **Engine** says the model is not installed and which file
is missing. With them, the strip along the bottom counts photos as they are made searchable.
Outside Aspire the engine looks in `models` inside its data folder, or wherever
`Engine:ModelsDirectory` points. A debug build of the Windows app run from the repository
(`dotnet run --project src/NeonSift.Windows`) uses the
repository's `models` folder when neither of those is there.

### The Snapdragon NPU

On a Snapdragon PC the ARM64 engine can run the model on the Hexagon NPU. The software that
drives the NPU is Qualcomm's, under Qualcomm's license, and NeonSift does not contain it.
The app offers to set it up the first time it is opened, and **Engine** says where
Qualcomm's license is: if you choose to, NeonSift asks Windows to install it (Windows ML's
provider catalog; Windows 11 version 24H2 or later), and the app starts its engine again to
use the NPU. Until then, and if you never do, the CPU
does the work and nothing is asked of Windows. The same screen stops using it again.

The first time the NPU is used, the engine compiles each half of the model for the machine
(about four seconds each) and keeps the result in `npu-cache` inside its data folder (about
720 MB); after that it starts in well under a second. **Engine** shows which backend is in
use, and if the NPU could not be used it says why and carries on with the CPU. Nothing falls
back without saying so.

On battery, embedding rests between photos; with battery saver on, or when Windows is
slowing the processor to cool down, it waits. Browsing and searching are not affected, and
the strip along the bottom says what is happening.

| Setting | Values | Default |
|---|---|---|
| `Engine:Backend` | `auto`, `qnn-htp`, `cpu`. A backend asked for by name is used or reported as the problem, never swapped | `auto` |
| `Engine:Npu:PerformanceMode` | `burst`, `sustained_high_performance`, `high_performance`, `balanced`, `low_balanced`, `high_power_saver`, `power_saver`, `low_power_saver`, `extreme_power_saver`, `default` | `burst` |
| `Engine:LiveFolders` | `false` stops the engine from watching folders for changes; they are then scanned at start, when a drive returns and when asked, and the switch in **Settings** cannot turn it on | on |
| `Engine:ScanEveryMinutes` | Minutes between scans of every connected folder, watched or not; `0` for never | `15` |
| `Engine:IdleEncoderMinutes` | Minutes without a search or a new photo after which the engine gives back the memory of the search model; the next one loads it again. At most 1440 (a day); `0` keeps it | `10` |
| `Engine:Throttle` | `off` embeds at full speed whatever the power source or temperature | on |

Set them as environment variables with `__` for `:` (`Engine__Backend=cpu`), or in the
engine's `appsettings.json`.

NeonSift only reads from watched folders. Its own data (a SQLite catalog and a thumbnail cache) lives in
`%LOCALAPPDATA%\NeonSift`, or `%LOCALAPPDATA%\NeonSift-Dev` when started through Aspire.

## Open the library from another device

Off unless you ask for it. Start NeonSift with access from other devices turned on:

```powershell
$env:NeonSift__Lan = 'true'; dotnet run --project src/NeonSift.AppHost
```

Windows may ask whether to let NeonSift through the firewall the first time; allow it on
private networks only. Then, on the computer NeonSift runs on, open **Settings**, then **Devices**. It shows
the address to open on the other device (`https://<this computer>:7321/`) and, with **Show a
pairing code**, a six-digit code and a QR code. The code works once, for five minutes.

On the phone, tablet or other computer, scan the QR code or open the address and type the
code. The browser warns first that it cannot check who the computer is, because the
certificate was made on your computer and not by a company the browser knows; **Devices**
shows the certificate's fingerprint to compare. A paired device can browse and search. It
cannot add, remove or scan folders, and **Devices** lists it with a **Remove** button that
takes its access away at once.

Without `NeonSift__Lan` nothing listens beyond the computer itself.

The Windows app has its own switch: **Settings**, **Devices**, **Turn on access from other devices**. It
starts the app's engine again listening on your network, and **Turn off** undoes it. The
app serves the NeonSift app on a phone (below), not browsers; for browsers on other
devices, run from source as above. **Devices** also says when Windows Firewall is why a
phone gets no answer, and **Allow through Windows Firewall** adds the one rule that lets
the engine answer on Private networks.

## The Android app

The phone app shows the same library, from the computer. It holds no photos, and its only
permission is the network. On Android 17 the phone asks once whether NeonSift may connect
to devices on your network; it cannot reach the computer without a yes.

<p><img src="docs/images/phone-pairing.jpg" alt="The phone app's pairing screen" width="240"> <img src="docs/images/phone-grid.jpg" alt="The photo grid on the phone" width="240"> <img src="docs/images/phone-search.jpg" alt="A search by description on the phone" width="240"></p>

*Pairing, the library, and a search. Generated pictures; the phone's own clock and status icons are painted out.*

1. On the computer, turn on access from other devices (above) and open **Settings**, then **Devices**.
2. Choose **Show a pairing code**.
3. Point the phone's camera at the QR code and open the link it offers. The app asks
   whether to pair with the computer at that address; choose **Pair**.

If the camera does not offer the link, type the computer's address and the code into the
app. It then shows the computer's certificate fingerprint; pair only if it is the one
**Devices** shows. From then on the app talks only to the computer with that certificate.
**Remove** on the computer's **Devices** takes the phone's access away at once, and
**Settings**, **Engine** in the app has **Forget this computer**.

A signed copy is on the [release page](https://github.com/mikelor/NeonSift/releases/latest)
as an `.apk`: download it on the phone and open it. It is in no store.

To build it and put it on a phone attached with USB or wireless debugging (a copy built
this way is signed with a development key, and a released one will not install over it):

```powershell
dotnet build src/NeonSift.Maui -t:Run
```

`./scripts/dev-phone.ps1 wifi` attaches a phone over wireless debugging (Settings >
Developer options on the phone). The port it forwards is not used by the app, which reaches
the computer over the network as an installed one would.

## Build and test

```powershell
dotnet build
```

```powershell
dotnet test
```

Both are for the solution, which holds everything but the Android app. That one is built by
itself, and needs its workload:

```powershell
dotnet build src/NeonSift.Maui
```

Build NeonSift for Windows, the app with the native engine beside it, as a folder that runs
where it is put:

```powershell
./scripts/publish-app.ps1
```

The folder (`artifacts\app\win-arm64`) is about 131 MB on ARM64 (measured on a Snapdragon X2
Elite) and needs nothing installed first. Run `NeonSift.exe` in it. The embedding model is
not in the folder: the app offers to download it, or put it in
`%LOCALAPPDATA%\NeonSift\models`, which is also where the catalog is kept.

Check that the published app opens (it starts the engine, shows the folders and the photos,
searches and filters them, and opens each part of Settings):

```powershell
./scripts/check-app-opens.ps1
```

### Start it as a new computer would

To try a clean install (the offers over the photos, the model's download, setting up the
NPU) nothing of yours has to be deleted. Everything NeonSift keeps is in its data folder, so
an empty one makes it a new computer. Close NeonSift, then start the published app on
a folder of its own:

```powershell
$env:Engine__DataDirectory = "$env:TEMP\neonsift-fresh"; New-Item -ItemType Directory -Force "$env:Engine__DataDirectory\models" | Out-Null; .\artifacts\app\win-arm64\NeonSift.exe
```

The variable holds for that PowerShell window only; your own library in
`%LOCALAPPDATA%\NeonSift` is not touched. The empty `models` folder is for a debug build
(`dotnet run --project src/NeonSift.Windows`), which would otherwise use the repository's
`models` folder and find the model already there; the published app has no such rule.

You should see "Search needs its model." over the photos and, on a Snapdragon PC, "This
computer has a Snapdragon NPU."; once both are answered, "May NeonSift look for a newer
version of itself?". Both cards are under **Settings**, **Engine**. **Download the
search model** is a real download of 1.4 GB into that folder.

What is kept where, for putting one thing back to new without the rest:

| In the data folder | What it is | Without it |
|---|---|---|
| `models` | The search model's files | The model is offered again |
| `model-declined.txt` | "Not now" to the model | The line over the photos comes back |
| `npu-licence-accepted.txt` | That Qualcomm's license was accepted, and when | The NPU is offered again |
| `npu-declined.txt` | "Not now" to the NPU, or **Stop using the NPU** | The line over the photos comes back |
| `npu-cache` | The model as compiled for the NPU (about 720 MB) | Compiled again at the next start |
| `map-turned-on.txt` | That the map was turned on, when, and for which server (as a hash) | The map is off |
| `map-turned-off.txt` | That the map was turned off when the file above could not be deleted | If that file is there, the map is on |
| `map-server.txt` | The map server chosen in place of OpenStreetMap's. Its address is in plain text and may hold a key of yours: leave this file out when you share the folder | OpenStreetMap's again, and the map is off |
| `map-tiles` | The map's pictures, kept as long as the map's server says (500 MB at most) | Fetched again as the map is looked at |
| `map-strip-follows.txt` | That **Photos in view** is on: the strip under the map follows it | Off |
| `app-settings.json` | Whether access from other devices is on | Off |
| `update-check.json` | The answer to "May NeonSift look for a newer version of itself?", and when it last looked | The question is asked again; nothing is asked of GitHub until it is answered |

To start over, delete the folder:

```powershell
Remove-Item "$env:TEMP\neonsift-fresh" -Recurse -Force
```

**The NPU's software is not in the data folder.** Windows installs Qualcomm's provider once
for every app and keeps it, so on a computer where the NPU was ever set up, **Set up the
NPU** finishes almost at once and shows no progress. Windows ML has no call that removes a
provider; it is an ordinary app package, and removing the package has Windows download it
again. This is not a step Microsoft documents for Windows ML, and anything else on the
computer that uses the NPU through Windows ML 2.x downloads it again when it next runs. With
NeonSift closed:

```powershell
Get-AppxPackage *WinML.Qualcomm.QNN.EP* | Select-Object Name, Version
```

```powershell
Get-AppxPackage MicrosoftCorporationII.WinML.Qualcomm.QNN.EP.2 | Remove-AppxPackage
```

```powershell
Get-AppxPackage Microsoft.WinML.Qualcomm.QNN.EP.Framework.2 | Remove-AppxPackage
```

The first lists what is there. The names ending in `.2` are the ones Windows ML 2.x uses,
which is what NeonSift is built on; leave a `1.8` package alone, other apps use it. Windows
refuses to remove the framework package while something installed depends on it, and the
first removal may be enough without it. Windows keeps these up to date by itself, so try the
setup soon after. **Set up the NPU** puts it back.

Make the installer from the published app folder (the WiX build tools come from NuGet the first time):

```powershell
./scripts/build-installer.ps1
```

The result is `artifacts\installer\NeonSift-<version>-arm64.msi`, about 34 MB. It installs
for the person who runs it, without an administrator, and is not signed. The version is
`NeonSiftVersion` in `Directory.Build.props`. Pushing a `v*` tag builds both installers and
leaves a draft release ([release.yml](.github/workflows/release.yml)).

Make a library of 100,000 generated photos to measure against (5 GB; the design document,
5.2, has the numbers from the reference machine):

```powershell
dotnet run -c Release --project tests/NeonSift.Benchmarks -- make-library D:\NeonSiftTestLibrary
```

Measure how well search finds photos. The script downloads a public labeled set (1.07 GB) and
keeps the photos whose license allows it; the design document, 5.2, has the numbers:

```powershell
./scripts/fetch-recall-set.ps1
$env:NEONSIFT_MODELS = "$PWD\models"
dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-recall artifacts\recall-set --backend cpu
```

Add `--names` to put the photos in a catalog under their file names and search names too,
which shows whether that costs any recall.

Time how long albums and tags take to find their photos again after a scan, on a made-up
catalog (no photos or model needed):

```powershell
dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-reattach --count 100000 --every 5
```

Publish the engine alone as a single native executable:

```powershell
dotnet publish src/NeonSift.Engine -c Release -r win-arm64
```

The ARM64 engine is about 53 MB: the native executable, and the Windows ML runtime with its
ONNX Runtime. It contains nothing of Qualcomm's; the NPU's software is installed by Windows
when a person asks for it (see [The Snapdragon NPU](#the-snapdragon-npu)). The x64 engine
has no NPU support.

After adding, removing or updating a package, write the license inventory again:

```powershell
dotnet restore src/NeonSift.Maui
```

```powershell
./scripts/license-inventory.ps1
```

It reads which packages the build resolved, and each package's own license, from the
restored packages on disk (the Android app is restored by itself because it is not in the
solution, and its packages are listed too). It writes `src/NeonSift.Presentation/Licenses/inventory.json`,
which the **About** screen shows, and the tables in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md); neither is edited by hand. It stops when
it cannot tell a package's license: say what it is in `eng/licenses/config.json`, with the
reason. CI runs it with `-Check` and fails when the two files are not what it would write.

## Repository layout

| Path | What it is |
|---|---|
| `src/NeonSift.AppHost` | Aspire orchestration for development |
| `src/NeonSift.ServiceDefaults` | Telemetry, health checks and service discovery shared by the hosts |
| `src/NeonSift.Contracts` | Types that cross the engine API, with source-generated JSON |
| `src/NeonSift.Client` | `INeonSiftClient`, the only way UI code reaches the engine |
| `src/NeonSift.Engine` | Headless engine: catalog, media, inference, search. Native AOT |
| `src/NeonSift.EngineHost` | Starts the engine process and keeps it running, for the app |
| `src/NeonSift.Presentation` | What the screens share with no UI framework: wording, paging, live updates, the license inventory |
| `src/NeonSift.UI` | Razor components shared by every front end |
| `src/NeonSift.Maui` | The Android app (.NET MAUI): the Razor screens, paired with a computer. Not in the solution; built by itself |
| `src/NeonSift.Windows` | The Windows app (WinUI 3, Native AOT), with its own engine. It is what the installer installs |
| `src/NeonSift.Web` | Blazor Server host for browsers |
| `tests/` | Engine tests, tests of what the screens share, UI component tests, web host tests, benchmarks |
| `scripts/` | Publishing the app, checking that it opens, building the installer, writing the license inventory |
| `eng/licenses` | What the license inventory cannot read from a package: standard license texts, and the few licenses stated by hand |

Build output goes to `artifacts/`. Package versions are managed centrally in `Directory.Packages.props`.

## How the work is organized

From v0.2, each release is a milestone. Its main pieces of work are GitHub issues labeled
[`feature`](https://github.com/mikelor/NeonSift/issues?q=label%3Afeature), with the individual tasks as
their sub-issues; section 5.3 of the design document is the plan they come from. v0.1 was built in
sprints: issues labeled [`sprint`](https://github.com/mikelor/NeonSift/issues?q=label%3Asprint), grouped
by milestones M0–M5 and v0.1, with the table in section 10.1.

## License

NeonSift is under the MIT license: see [LICENSE](LICENSE). What it is built from, and under
what licenses, is in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and on the app's
**About** screen.

The artwork is licensed apart from the code: the images in `docs/brand/`, the mark, and the
icons made from it are under
[CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/) (credit NeonSift; no
commercial use). The MIT license does not cover them.
