using System.Text.Json.Serialization;

namespace NeonSift.Contracts;

/// <summary>
/// Source-generated JSON metadata for every type that crosses the engine API.
/// Reflection-based serialization is not used anywhere, so the engine stays Native AOT compatible.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SystemInfo))]
[JsonSerializable(typeof(AddRootRequest))]
[JsonSerializable(typeof(RootInfo))]
[JsonSerializable(typeof(IReadOnlyList<RootInfo>))]
[JsonSerializable(typeof(IReadOnlyList<VolumeInfo>))]
[JsonSerializable(typeof(IngestionStatus))]
[JsonSerializable(typeof(AssetPage))]
[JsonSerializable(typeof(AssetIdPage))]
[JsonSerializable(typeof(AssetBatch))]
[JsonSerializable(typeof(AssetDetail))]
[JsonSerializable(typeof(AlbumInfo))]
[JsonSerializable(typeof(IReadOnlyList<AlbumInfo>))]
[JsonSerializable(typeof(AlbumNameRequest))]
[JsonSerializable(typeof(AlbumPhotosRequest))]
[JsonSerializable(typeof(AlbumPhotosResult))]
[JsonSerializable(typeof(TagInfo))]
[JsonSerializable(typeof(IReadOnlyList<TagInfo>))]
[JsonSerializable(typeof(TagNameRequest))]
[JsonSerializable(typeof(TagPhotosRequest))]
[JsonSerializable(typeof(TagPhotosResult))]
[JsonSerializable(typeof(KeepFile))]
[JsonSerializable(typeof(KeepImportResult))]
[JsonSerializable(typeof(FilterChoices))]
[JsonSerializable(typeof(DuplicatePage))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(SearchRequest))]
[JsonSerializable(typeof(SearchResponse))]
[JsonSerializable(typeof(ApiError))]
[JsonSerializable(typeof(PairingCode))]
[JsonSerializable(typeof(ClaimPairingRequest))]
[JsonSerializable(typeof(PairedDevice))]
[JsonSerializable(typeof(DeviceInfo))]
[JsonSerializable(typeof(IReadOnlyList<DeviceInfo>))]
[JsonSerializable(typeof(LanStatus))]
[JsonSerializable(typeof(NpuSetup))]
[JsonSerializable(typeof(MapSetup))]
[JsonSerializable(typeof(MapServerChoice))]
[JsonSerializable(typeof(ModelSetup))]
public sealed partial class NeonSiftJsonContext : JsonSerializerContext;
