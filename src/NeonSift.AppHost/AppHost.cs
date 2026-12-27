// Development-time orchestration only. In production the Windows app supervises the engine.
var builder = DistributedApplication.CreateBuilder(args);

// Development runs keep their catalog apart from an installed NeonSift's.
var devData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeonSift-Dev");

var engine = builder.AddDotnetProject("engine", "../NeonSift.Engine/NeonSift.Engine.csproj")
    .WithEnvironment("Engine__DataDirectory", devData)
    .WithHttpHealthCheck("/health");

builder.AddDotnetProject("web", "../NeonSift.Web/NeonSift.Web.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(engine)
    .WaitFor(engine);

builder.Build().Run();
