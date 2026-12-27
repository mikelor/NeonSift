// Spike #24 — how should IngestionStatus cross the wire?
// Compares four shapes through the System.Text.Json source generator, under the JIT
// and under Native AOT:
//   1. a C# 15 union with default (token-kind) classification
//   2. the same union with the built-in structural classifier
//   3. a C# 15 closed hierarchy with an inferred type discriminator
//   4. a classic abstract record with explicit [JsonDerivedType] attributes
using System.Runtime;
using System.Text.Json;
using System.Text.Json.Serialization;

Console.WriteLine($"mode: {(JitInfo.GetCompiledMethodCount() == 0 ? "Native AOT" : "JIT")}");

Console.WriteLine("\n--- 1. union, default classification");
foreach (PlainStatus s in new PlainStatus[] { new Idle(120, 100), new Paused("battery saver") })
{
    Console.WriteLine(Try(() =>
    {
        string json = JsonSerializer.Serialize(s, SpikeJsonContext.Default.PlainStatus);
        var back = JsonSerializer.Deserialize(json, SpikeJsonContext.Default.PlainStatus);
        return $"{json}  ->  {back.Value}";
    }));
}

Console.WriteLine("\n--- 2. union, structural classifier (cases told apart by property names)");
foreach (StructuralStatus s in new StructuralStatus[]
{
    new Idle(120, 100), new Scanning("LUMIX_SD", 4211), new Processing(900, 640, 3571, 41.5, "qnn-htp"),
    new Paused("battery saver"), new Faulted("thumbnail", "codec missing"),
})
{
    Console.WriteLine(Try(() =>
    {
        string json = JsonSerializer.Serialize(s, SpikeJsonContext.Default.StructuralStatus);
        var back = JsonSerializer.Deserialize(json, SpikeJsonContext.Default.StructuralStatus);
        return $"{json}  ->  {back.Value}";
    }));
}

Console.WriteLine("\n--- 3. closed hierarchy, inferred discriminator");
foreach (ClosedStatus s in new ClosedStatus[]
{
    new ClosedIdle(120, 100), new ClosedScanning("LUMIX_SD", 4211),
    new ClosedPaused("battery saver"), new ClosedFaulted("thumbnail", "codec missing"),
})
{
    Console.WriteLine(Try(() =>
    {
        string json = JsonSerializer.Serialize(s, SpikeJsonContext.Default.ClosedStatus);
        var back = JsonSerializer.Deserialize(json, SpikeJsonContext.Default.ClosedStatus);
        return $"{json}  ->  {Describe(back!)}";
    }));
}

Console.WriteLine("\n--- 4. abstract record, explicit [JsonDerivedType]");
foreach (StatusDto dto in new StatusDto[] { new IdleDto(120, 100), new PausedDto("thermal"), new FaultedDto("thumbnail", "codec missing") })
{
    Console.WriteLine(Try(() =>
    {
        string json = JsonSerializer.Serialize(dto, SpikeJsonContext.Default.StatusDto);
        var back = JsonSerializer.Deserialize(json, SpikeJsonContext.Default.StatusDto);
        return $"{json}  ->  {back}";
    }));
}

Variant5.Run();
return 0;

// No discard arm: this compiles only if the compiler treats the closed hierarchy as exhaustive.
static string Describe(ClosedStatus s) => s switch
{
    ClosedIdle i => $"Idle({i.Browsable},{i.Searchable})",
    ClosedScanning sc => $"Scanning({sc.VolumeLabel},{sc.FilesDiscovered})",
    ClosedPaused p => $"Paused({p.Reason})",
    ClosedFaulted f => $"Faulted({f.Stage}: {f.Reason})",
};

static string Try(Func<string> f)
{
    try { return f(); }
    catch (Exception ex) { return $"THREW {ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}"; }
}

public sealed record Idle(long Browsable, long Searchable);
public sealed record Scanning(string VolumeLabel, int FilesDiscovered);
public sealed record Processing(int Thumbnailed, int Embedded, int Remaining, double AssetsPerSecond, string Backend);
public sealed record Paused(string Reason);
public sealed record Faulted(string Stage, string Reason);

public union PlainStatus(Idle, Paused);

[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
public union StructuralStatus(Idle, Scanning, Processing, Paused, Faulted);

[JsonPolymorphic(InferClosedTypePolymorphism = true, TypeDiscriminatorPropertyName = "kind")]
public closed record ClosedStatus;
public sealed record ClosedIdle(long Browsable, long Searchable) : ClosedStatus;
public sealed record ClosedScanning(string VolumeLabel, int FilesDiscovered) : ClosedStatus;
public sealed record ClosedPaused(string Reason) : ClosedStatus;
public sealed record ClosedFaulted(string Stage, string Reason) : ClosedStatus;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(IdleDto), "idle")]
[JsonDerivedType(typeof(PausedDto), "paused")]
[JsonDerivedType(typeof(FaultedDto), "faulted")]
public abstract record StatusDto;
public sealed record IdleDto(long Browsable, long Searchable) : StatusDto;
public sealed record PausedDto(string Reason) : StatusDto;
public sealed record FaultedDto(string Stage, string Reason) : StatusDto;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PlainStatus))]
[JsonSerializable(typeof(StructuralStatus))]
[JsonSerializable(typeof(ClosedStatus))]
[JsonSerializable(typeof(StatusDto))]
[JsonSerializable(typeof(NamedStatus))]
public sealed partial class SpikeJsonContext : JsonSerializerContext;

// 5. The candidate for NeonSift.Contracts: closed (compiler-checked exhaustiveness) plus
//    explicit discriminator names, so renaming a C# type never changes the wire format.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(NamedIdle), "idle")]
[JsonDerivedType(typeof(NamedPaused), "paused")]
[JsonDerivedType(typeof(NamedFaulted), "faulted")]
public closed record NamedStatus;
public sealed record NamedIdle(long Browsable, long Searchable) : NamedStatus;
public sealed record NamedPaused(string Reason) : NamedStatus;
public sealed record NamedFaulted(string Stage, string Reason) : NamedStatus;

public static class Variant5
{
    public static string Describe(NamedStatus s) => s switch
    {
        NamedIdle i => $"Idle({i.Browsable},{i.Searchable})",
        NamedPaused p => $"Paused({p.Reason})",
        NamedFaulted f => $"Faulted({f.Stage}: {f.Reason})",
    };

    public static void Run()
    {
        Console.WriteLine("\n--- 5. closed hierarchy, explicit discriminator names");
        foreach (NamedStatus s in new NamedStatus[] { new NamedIdle(120, 100), new NamedPaused("thermal"), new NamedFaulted("thumbnail", "codec missing") })
        {
            try
            {
                string json = JsonSerializer.Serialize(s, SpikeJsonContext.Default.NamedStatus);
                var back = JsonSerializer.Deserialize(json, SpikeJsonContext.Default.NamedStatus);
                Console.WriteLine($"{json}  ->  {Describe(back!)}");
            }
            catch (Exception ex) { Console.WriteLine($"THREW {ex.GetType().Name}: {ex.Message.Split('\n')[0]}"); }
        }
    }
}
