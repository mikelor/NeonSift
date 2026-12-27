# NeonSift

[![CI](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml/badge.svg)](https://github.com/mikelor/NeonSift/actions/workflows/ci.yml)

Local-first semantic photo cataloging and instant vector search, built natively for Windows on ARM.

Point NeonSift at folders, external drives and camera cards. It catalogs everything and lets you
find photos by describing them, with all processing on your own machine. It is built first for
Snapdragon PCs and their NPU, with a pluggable inference layer so other accelerators can follow.

> **Status:** early development. The scaffold runs end to end; cataloging and search are not built yet.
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
