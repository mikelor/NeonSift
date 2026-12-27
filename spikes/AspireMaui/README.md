# Spike #25 — Aspire MAUI integration on .NET 11

**Question.** Does the preview `Aspire.Hosting.Maui` integration work for a Blazor Hybrid app
on .NET 11, so the MAUI app can join the development loop in sprints 9 and 11?

**Answer.** Yes, for what NeonSift needs. On Windows and on an Android phone the MAUI app
starts from the AppHost and reaches the real engine through service discovery. Windows also
reports logs and traces to the dashboard. The phone does not: its telemetry never arrived.
The phone reaches the engine through `adb reverse` over wireless debugging, not through a
Dev Tunnel, so the engine stays on loopback.

Tried on a Snapdragon X2 Elite, Windows 11, .NET SDK 11.0.101, Aspire CLI 17.0.0,
`Aspire.Hosting.AppHost` 17.0.2, `Aspire.Hosting.Maui` 17.0.2-preview.1.26615.6, MAUI workloads
`maui-windows` 11.0.0 and `android` 37.2.31. Phone: Samsung
SM-S936U1, Android 17, attached over wireless debugging.

## What is here

| Project | What it is |
|---|---|
| `SpikeApp` | `dotnet new maui-blazor`, cut down to Windows and Android. Calls the engine through `INeonSiftClient` from `src/NeonSift.Client` |
| `SpikeApp.MauiServiceDefaults` | `dotnet new maui-aspire-servicedefaults`, unchanged |
| `SpikeHost` | AppHost with the real `NeonSift.Engine` and the MAUI app |

AppHost:

```csharp
var engine = builder.AddDotnetProject("engine", "../../../src/NeonSift.Engine/NeonSift.Engine.csproj")
    .WithHttpHealthCheck("/health");

var app = builder.AddMauiProject("app", "../SpikeApp/SpikeApp.csproj");
app.AddWindowsDevice().WithReference(engine);
```

MAUI app:

```csharp
builder.AddServiceDefaults();
builder.Services.AddHttpClient<INeonSiftClient, NeonSiftHttpClient>(client =>
    client.BaseAddress = new Uri("https+http://engine"));
```

## Results

| Check | Result |
|---|---|
| MAUI Blazor Hybrid app registered in an AppHost | Works. Shows as resource `app-windows` |
| Windows target reaches the engine through service discovery | Works. `https+http://engine` resolved to `http://localhost:5310`; the page showed the engine's `SystemInfo` |
| Telemetry from Windows in the dashboard | Works. Structured logs, and one trace joining the app's `GET` to the engine's `GET /api/v1/system` |
| Android target builds | Works (`net11.0-android`, zero warnings) |
| Android phone reaches the engine (through `adb reverse`, not a Dev Tunnel) | Works. The app on the phone showed the engine's `SystemInfo` |
| Telemetry from Android | **Does not arrive**, even with the dashboard's port forwarded. See below |

Things worth knowing:

- **The MAUI resource does not start with the AppHost.** It sits at `NotStarted` until started
  from the dashboard or with `aspire resource app-windows start`. Starting it builds the app
  (about 15 s here) and then launches it.
- **A single `TargetFramework` in a parent `Directory.Build.props` breaks MAUI restore.** The
  build failed with NETSDK1047 ("no target for net11.0-windows10.0.19041.0/win-arm64") until
  this folder got its own props file. The repository's root `Directory.Build.props` also sets
  `TargetFramework`, so `NeonSift.Maui` will need the same care in sprint 9.
- The service-defaults template pins older packages (ServiceDiscovery and Resilience 9.0.0,
  OpenTelemetry 1.15.x). They worked; the real project should move them to the repository's
  central versions.
- The AppHost restore warns about YamlDotNet 18.1.0 (NU1903). The main solution already pins
  18.1.2 for this.
- The integration is still marked preview, and the documentation says Visual Studio 2026
  support is incomplete. Everything here was driven from the Aspire CLI.

## Android

No Dev Tunnel is used. `scripts/dev-phone.ps1` attaches the phone over wireless debugging
(or USB) and runs `adb reverse`, so the phone's own `localhost:5310` arrives at the engine on
this machine. The AppHost gives Android the same reference as Windows:

```csharp
app.AddAndroidDevice().WithReference(engine);
```

and the app allows plain HTTP to `localhost` only
(`Platforms/Android/Resources/xml/network_security_config.xml`).

What happened on the phone:

- Starting the `app-android-device` resource built, installed and launched the app (about
  70 s the first time).
- The integration passes configuration to Android as environment entries baked into the
  build, including `SERVICES__ENGINE__HTTP__0=http://localhost:5310`. No tunnel is needed
  for that address to be handed over; `adb reverse` is what makes it reachable.
- The integration launches with `adb -d`, yet it deployed to the phone over wireless
  debugging with no cable attached.
- **Only one Android device should be attached.** A TV on the same network that advertises
  the older `adb tcpip` mode got connected during testing, twice. `dev-phone.ps1` now reports
  such devices, does not connect to them on its own, and does not remember their address.
- **Telemetry did not arrive, and a time-boxed look did not fix it.** What is known:
  - The app is told to send OTLP to `https://localhost:21069` with the gRPC protocol.
    Forwarding that port (`dev-phone.ps1 wifi -Port 21069`) is not enough: the dashboard shows
    the engine's spans but nothing from the phone, and nothing is logged on the phone.
  - A plain `HttpClient` request from the app to that address fails with
    `SSLProtocolException: Failure in SSL library, usually a protocol error`. So the failure
    is at the TLS layer. Whether the exporter fails for the same reason (certificate trust,
    or protocol negotiation) is not established; the home page prints this probe as
    `SPIKE-OTLP` in logcat.
  - Switching the dashboard to a plain-HTTP OTLP endpoint
    (`ASPIRE_DASHBOARD_OTLP_HTTP_ENDPOINT_URL` plus `ASPIRE_ALLOW_UNSECURED_TRANSPORT`), which
    makes the exporter use `http/protobuf`, **crashed the app on every launch**: a
    `TargetInvocationException` from `OtlpExporterOptionsExtensions.TryEnableIHttpClientFactoryIntegration`
    while the meter provider was being built in the service-defaults initializer. The inner
    exception was not captured. A circular dependency with the template's default HTTP
    handlers (resilience, service discovery) is suspected, not confirmed. The setting was
    reverted.
  - Not tried: giving the exporter its own `HttpClient`
    (`OtlpExporterOptions.HttpClientFactory`), or installing the development certificate on
    the phone.
- `Console.WriteLine` from the app goes to `adb logcat` (tag `DOTNET`), not to the Aspire
  resource log.

The documented alternative is a Dev Tunnel (`AddDevTunnel(...).WithAnonymousAccess()` plus
`WithOtlpDevTunnel()`), which would probably fix telemetry. It publishes the engine on a
public URL while the AppHost runs, which is the opposite of NeonSift's local-first rule, so
it is not used here.

## Recommendation

- **Windows (sprint 9): use the integration.** It gives the MAUI app the same service
  discovery and dashboard as the web host for a few lines of code.
- **Android (sprint 11): use the integration with `adb reverse`** through
  `scripts/dev-phone.ps1`. Phone telemetry is missing from the dashboard; the engine's own
  traces still show every request the phone makes. Pick it up in sprint 11 starting from
  the two untried fixes above. Do not use Dev Tunnels.

## Run

```
cd spikes/AspireMaui/SpikeHost
aspire start
aspire wait engine --status healthy
aspire resource app-windows start
aspire logs app-windows        # look for SPIKE-RESULT
aspire otel traces
aspire stop
```

Android, with the phone attached first:

```
./scripts/dev-phone.ps1 wifi           # from the repository root
cd spikes/AspireMaui/SpikeHost
aspire start -- --android
aspire resource app-android-device start
adb logcat -d -s DOTNET:*      # look for SPIKE-RESULT
```
