// Spike #25: the real engine plus a throwaway MAUI Blazor Hybrid app under one AppHost.
var builder = DistributedApplication.CreateBuilder(args);

var engine = builder.AddDotnetProject("engine", "../../../src/NeonSift.Engine/NeonSift.Engine.csproj")
    .WithHttpHealthCheck("/health");

var app = builder.AddMauiProject("app", "../SpikeApp/SpikeApp.csproj");

// Windows reaches the engine on localhost; no tunnel involved.
app.AddWindowsDevice()
    .WithReference(engine);

// Android gets the same http://localhost:5310 address as Windows. It works on the phone
// because scripts/dev-phone.ps1 forwards the phone's localhost:5310 to this machine with
// `adb reverse`. No Dev Tunnel, so the engine is never published beyond loopback.
// Off unless asked for:  aspire start -- --android   (or SPIKE_ANDROID=1)
if (args.Contains("--android") || Environment.GetEnvironmentVariable("SPIKE_ANDROID") == "1")
{
    app.AddAndroidDevice()
        .WithReference(engine);
}

builder.Build().Run();
