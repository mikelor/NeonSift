# NeonSift

[![CI](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml/badge.svg)](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml)

Local-first semantic photo cataloging and instant vector search, built natively for Windows on ARM.

Point NeonSift at folders, external drives and camera cards. It catalogs everything and lets you
find photos by describing them, with all processing on your own machine. It is built first for
Snapdragon PCs and their NPU, with a pluggable inference layer so other accelerators can follow.

> **Status:** early development. You can add folders, watch them being cataloged, and browse
> every photo in a grid that stays quick at 100,000 photos. Files that are moved or renamed are
> followed, and photos on unplugged drives stay browsable. With the model installed, every
> photo is embedded on the CPU and you can search by describing a picture in words, or ask
> for photos that look like one you have open.
> See the [design document](docs/ARCHITECTURE_AND_PDD.md) for the plan.

![The photo grid](docs/images/photos-grid.jpg)

*Generated pictures, not anyone's photos.*

## Prerequisites

- Windows 11 (ARM64 or x64)
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- [Aspire CLI](https://aspire.dev) 17 or later
- To publish the engine as Native AOT: Visual Studio with the **Desktop development with C++**
  workload, plus the **C++ ARM64 build tools** component on ARM64 machines

## Run it

```powershell
aspire run
```

This starts the engine and the web host and opens the Aspire dashboard, where you can see both
resources, their logs, traces and metrics. Open the `web` resource to see the app.

Open **Folders**, type the path of a folder that holds photos (for example `D:\Photos`) and
choose **Add folder**. The strip along the bottom counts up as the folder is scanned, and the
photos appear under **Photos**, newest first. Select a photo to see it larger with its details;
the arrow keys move between photos.

Folders are added from the computer NeonSift runs on, because a folder is named by its path
there. HEIC, AVIF and camera RAW files need the matching Windows codec extensions; **Engine**
lists the formats this machine can decode.

### The search model

Photos become searchable once the embedding model is in place. It is not in this repository
(1.4 GB) and nothing downloads it yet. It is SigLIP2 base patch16-224 (Apache-2.0): the float
ONNX export from Qualcomm AI Hub (`qai-hub-models fetch siglip2 -r onnx -p float`) and
`tokenizer.model` from `google/siglip2-base-patch16-224` on Hugging Face. Put the files in a
`models` folder at the root of the repository, which Git ignores:

```text
models/siglip2-float/siglip2-onnx-float/image_encoder_onnx/image_encoder.onnx  (+ image_encoder.data)
models/siglip2-float/siglip2-onnx-float/text_encoder_onnx/text_encoder.onnx    (+ text_encoder.data)
models/siglip2-tokenizer/tokenizer.model
```

Without them everything else works; **Engine** says the model is not installed and which file
is missing. With them, the strip along the bottom counts photos as they are made searchable.
Outside Aspire the engine looks in `models` inside its data folder, or wherever
`Engine:ModelsDirectory` points.

NeonSift only reads from watched folders. Its own data (a SQLite catalog and a thumbnail cache) lives in
`%LOCALAPPDATA%\NeonSift`, or `%LOCALAPPDATA%\NeonSift-Dev` when started through Aspire.

## Run against an Android phone

The engine only listens on loopback. To let a phone reach it during development without
opening it to the network, attach the phone and forward the engine's port:

```powershell
./scripts/dev-phone.ps1 wifi -DeviceAddress 192.168.x.x:PPPPP -PairingCode 123456   # first time
./scripts/dev-phone.ps1 wifi     # later: reconnect and forward
./scripts/dev-phone.ps1 usb      # the same over a cable
./scripts/dev-phone.ps1 status
```

The app on the phone can then use `http://localhost:5310`. Wireless debugging is under
Settings > Developer options on the phone; both devices must be on the same network.

## Build and test

```powershell
dotnet build
```

```powershell
dotnet test
```

Publish the engine as a single native executable:

```powershell
dotnet publish src/NeonSift.Engine -c Release -r win-arm64
```

## Repository layout

| Path | What it is |
|---|---|
| `src/NeonSift.AppHost` | Aspire orchestration for development |
| `src/NeonSift.ServiceDefaults` | Telemetry, health checks and service discovery shared by the hosts |
| `src/NeonSift.Contracts` | Types that cross the engine API, with source-generated JSON |
| `src/NeonSift.Client` | `INeonSiftClient`, the only way UI code reaches the engine |
| `src/NeonSift.Engine` | Headless engine: catalog, media, inference, search. Native AOT |
| `src/NeonSift.UI` | Razor components shared by every front end |
| `src/NeonSift.Web` | Blazor Server host for browsers |
| `tests/` | Engine tests, UI component tests, web host tests, benchmarks |

Build output goes to `artifacts/`. Package versions are managed centrally in `Directory.Packages.props`.

## How the work is organised

Work runs in weekly sprints, Saturday to Friday. Each sprint is a GitHub issue labelled
[`sprint`](https://github.com/mikelor/NeonSift/issues?q=label%3Asprint), with the individual tasks as
its sub-issues. Milestones M0–M5 and v0.1 group the sprints. The sprint table is in section 10.1 of the
design document.

## License

See [LICENSE](LICENSE).
