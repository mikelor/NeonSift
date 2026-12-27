using System.Text.Json.Serialization;

namespace NeonSift.Contracts;

/// <summary>
/// Source-generated JSON metadata for every type that crosses the engine API.
/// Reflection-based serialization is not used anywhere, so the engine stays Native AOT compatible.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SystemInfo))]
public sealed partial class NeonSiftJsonContext : JsonSerializerContext;
