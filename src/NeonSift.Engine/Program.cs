using NeonSift.Contracts;
using NeonSift.Engine.Api;

var builder = WebApplication.CreateSlimBuilder(args);

builder.AddServiceDefaults();

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, NeonSiftJsonContext.Default));

var app = builder.Build();

app.MapDefaultEndpoints();

var api = app.MapGroup("/api/v1");
api.MapSystemEndpoints();

app.Run();

/// <summary>Entry point; public so integration tests can host the engine in-process.</summary>
public partial class Program;
