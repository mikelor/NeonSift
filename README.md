# NeonSift

[![CI](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml/badge.svg)](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml)

Local-first semantic photo cataloging and instant vector search, built natively for Windows on ARM.

Point NeonSift at folders, external drives and camera cards. It catalogs everything and lets you
find photos by describing them, with all processing on your own machine. It is built first for
Snapdragon PCs and their NPU, with a pluggable inference layer so other accelerators can follow.

> **Status:** early development. The engine catalogs and hashes the folders you point it at, and
> follows files that are moved or renamed. Thumbnails, browsing and search are not built yet.
> See the [design document](docs/ARCHITECTURE_AND_PDD.md) for the plan.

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

There is no folder picker yet. Tell the engine which folder to watch through its API; the
**Library** card on the web page then counts up as the folder is scanned:

```powershell
Invoke-RestMethod http://localhost:5310/api/v1/roots -Method Post -ContentType application/json -Body (@{ path = 'D:\Photos' } | ConvertTo-Json)
```

NeonSift only reads from watched folders. Its own data (a SQLite catalog) lives in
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
| `tests/` | Engine tests, UI component tests, benchmarks |

Build output goes to `artifacts/`. Package versions are managed centrally in `Directory.Packages.props`.

## How the work is organised

Work runs in weekly sprints, Saturday to Friday. Each sprint is a GitHub issue labelled
[`sprint`](https://github.com/mikelor/NeonSift/issues?q=label%3Asprint), with the individual tasks as
its sub-issues. Milestones M0–M5 and v0.1 group the sprints. The sprint table is in section 10.1 of the
design document.

## License

See [LICENSE](LICENSE).
