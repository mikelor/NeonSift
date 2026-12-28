// Development-time orchestration only. In production the Windows app supervises the engine.
var builder = DistributedApplication.CreateBuilder(args);

// Development runs keep their catalog apart from an installed NeonSift's.
var devData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeonSift-Dev");

// The model is too large for Git; development runs read it from the repository's ignored models folder.
var models = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "models"));

// The engine answers only callers that hold this token (design 6.3). Aspire makes one and
// keeps it in the AppHost's user secrets, as a secret parameter the dashboard does not show.
var token = builder.AddParameter("engine-token", new GenerateParameterDefault { MinLength = 48, Special = false }, secret: true);

// Off unless asked for: with NeonSift__Lan=true in the environment, the engine and the web
// host also listen for paired devices on the network (design 6.4). Both read the one switch,
// and the web host reads the data folder for the certificate the two of them share.
var lan = string.Equals(builder.Configuration["NeonSift:Lan"], "true", StringComparison.OrdinalIgnoreCase) ? "true" : "false";

var engine = builder.AddDotnetProject("engine", "../NeonSift.Engine/NeonSift.Engine.csproj")
    .WithEnvironment("Engine__DataDirectory", devData)
    .WithEnvironment("Engine__ModelsDirectory", models)
    .WithEnvironment("Engine__Token", token)
    .WithEnvironment("Engine__Lan__Enabled", lan)
    .WithHttpHealthCheck("/health");

builder.AddDotnetProject("web", "../NeonSift.Web/NeonSift.Web.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(engine)
    .WithEnvironment("Engine__Token", token)
    .WithEnvironment("Engine__Lan__Enabled", lan)
    .WithEnvironment("Engine__DataDirectory", devData)
    .WaitFor(engine);

// The Windows app, pointed at this run's engine instead of starting its own (it does that
// whenever it is launched by itself). Started by hand from the dashboard, so that running
// the AppHost for the web host or the phone does not also open a window.
// The project also builds the Android app; NeonSiftAndroid=false leaves that out, so that
// this builds and runs the one thing that can run here. Both the build and the run read it.
builder.AddDotnetProject("app", "../NeonSift.Maui/NeonSift.Maui.csproj")
    .WithBuildEnvironment("NeonSiftAndroid", "false")
    .WithEnvironment("NeonSiftAndroid", "false")
    .WithReference(engine)
    .WithEnvironment("Engine__Token", token)
    .WithEnvironment("Engine__DataDirectory", devData)
    .WaitFor(engine)
    .WithExplicitStart();

builder.Build().Run();
