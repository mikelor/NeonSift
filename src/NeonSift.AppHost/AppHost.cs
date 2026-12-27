// Development-time orchestration only. In production the Windows app supervises the engine.
var builder = DistributedApplication.CreateBuilder(args);

var engine = builder.AddDotnetProject("engine", "../NeonSift.Engine/NeonSift.Engine.csproj")
    .WithHttpHealthCheck("/health");

builder.AddDotnetProject("web", "../NeonSift.Web/NeonSift.Web.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(engine)
    .WaitFor(engine);

builder.Build().Run();
