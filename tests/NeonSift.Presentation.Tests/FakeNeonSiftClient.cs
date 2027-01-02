using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

/// <summary>An engine client that does nothing; tests override the calls they care about.</summary>
internal class FakeNeonSiftClient : INeonSiftClient
{
    public virtual Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<SystemInfo>(new HttpRequestException("not configured"));

    public virtual Task<ModelSetup> GetModelSetupAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ModelSetup(ModelSetupState.Installed));

    public virtual Task<ModelSetup> DownloadModelAsync(CancellationToken cancellationToken = default) => GetModelSetupAsync(cancellationToken);

    public virtual Task<ModelSetup> DeclineModelAsync(CancellationToken cancellationToken = default) => GetModelSetupAsync(cancellationToken);

    public virtual Task<NpuSetup> GetNpuSetupAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new NpuSetup(NpuSetupState.Unavailable, "Not configured."));

    public virtual Task<NpuSetup> AcceptNpuLicenseAsync(CancellationToken cancellationToken = default) => GetNpuSetupAsync(cancellationToken);

    public virtual Task<NpuSetup> WithdrawNpuLicenseAsync(CancellationToken cancellationToken = default) => GetNpuSetupAsync(cancellationToken);

    public virtual Task<MapSetup> GetMapAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new MapSetup(IsOn: false, "tile.example.com", IsOwnServer: false, "credit", "https://example.com", MaxZoom: 19));

    public virtual Task<MapSetup> TurnMapOnAsync(CancellationToken cancellationToken = default) => GetMapAsync(cancellationToken);

    public virtual Task<MapSetup> TurnMapOffAsync(CancellationToken cancellationToken = default) => GetMapAsync(cancellationToken);

    public virtual Task<MapSetup> UseMapServerAsync(MapServerChoice? server, CancellationToken cancellationToken = default) => GetMapAsync(cancellationToken);

    public virtual Task<IReadOnlyList<VolumeInfo>> GetVolumesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<VolumeInfo>>([]);

    public virtual Task<IReadOnlyList<RootInfo>> GetRootsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RootInfo>>([]);

    public virtual Task<RootInfo> AddRootAsync(string path, CancellationToken cancellationToken = default) =>
        Task.FromException<RootInfo>(new NeonSiftApiException(new ApiError("invalid_path", "not configured")));

    public virtual Task<bool> RemoveRootAsync(long rootId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public virtual Task<FolderWatching> GetFolderWatchingAsync(CancellationToken cancellationToken = default) => Task.FromResult(new FolderWatching(IsOn: true));

    public virtual Task<FolderWatching> TurnFolderWatchingAsync(bool on, CancellationToken cancellationToken = default) => Task.FromResult(new FolderWatching(on));

    public virtual Task StartScanAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public virtual Task CancelScanAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public virtual Task<AssetPage> GetAssetsAsync(int skip = 0, int take = 100, PhotoFilter? filter = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AssetPage([], 0, skip));

    public virtual Task<byte[]?> GetMapTileAsync(int zoom, int x, int y, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);

    public virtual Task<MapGroups> GetMapGroupsAsync(MapView view, CancellationToken cancellationToken = default) => Task.FromResult(new MapGroups([], 0, 0));

    public virtual Task<AssetIdPage> GetAssetIdsBetweenAsync(long from, long to, int skip, int take, PhotoFilter? filter = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AssetIdPage([], 0, skip));

    public virtual Task<IReadOnlyList<AssetInfo>> GetAssetsByIdAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AssetInfo>>([]);

    public virtual Task<FilterChoices> GetFilterChoicesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new FilterChoices([], []));

    public virtual Task<DuplicatePage> GetDuplicatesAsync(int skip = 0, int take = 50, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DuplicatePage([], 0, skip, 0, 0));

    public virtual Task<IReadOnlyList<string>> GetSubfoldersAsync(Guid volumeId, string? folder, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public virtual Task<IReadOnlyList<AlbumInfo>> GetAlbumsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AlbumInfo>>([]);

    public virtual Task<AlbumInfo> CreateAlbumAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AlbumInfo(1, name, 0, null, DateTimeOffset.UnixEpoch));

    public virtual Task<AlbumInfo?> RenameAlbumAsync(long albumId, string name, CancellationToken cancellationToken = default) =>
        Task.FromResult<AlbumInfo?>(null);

    public virtual Task<bool> DeleteAlbumAsync(long albumId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public virtual Task<AlbumPhotosResult?> AddToAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<AlbumPhotosResult?>(null);

    public virtual Task<AlbumPhotosResult?> RemoveFromAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<AlbumPhotosResult?>(null);

    public virtual Task<IReadOnlyList<TagInfo>> GetTagsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TagInfo>>([]);

    public virtual Task<IReadOnlyList<TagInfo>> GetTagsOfAsync(IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TagInfo>>([]);

    public virtual Task<TagPhotosResult> TagAsync(string name, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(new TagPhotosResult(assetIds.Count, 0, 0, new TagInfo(1, name, assetIds.Count)));

    public virtual Task<TagPhotosResult?> UntagAsync(long tagId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<TagPhotosResult?>(null);

    public virtual Task<TagInfo?> RenameTagAsync(long tagId, string name, CancellationToken cancellationToken = default) =>
        Task.FromResult<TagInfo?>(null);

    public virtual Task<bool> DeleteTagAsync(long tagId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public virtual Task<string> ExportKeepAsync(CancellationToken cancellationToken = default) => Task.FromResult("{}");

    public virtual Task<KeepImportResult> ImportKeepAsync(string file, CancellationToken cancellationToken = default) =>
        Task.FromResult(new KeepImportResult(0, 0, 0, 0, 0, 0, 0, 0, 0, [], []));

    public virtual Task<AssetDetail?> GetAssetAsync(long assetId, CancellationToken cancellationToken = default) =>
        Task.FromResult<AssetDetail?>(null);

    public virtual Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SearchResponse([], 0, 1, "none"));

    public virtual string GetThumbnailUrl(string key) => $"thumbs/{key}";

    public virtual string GetMapTileUrls() => $"map/tiles/{MapTileAddress.Pattern}";

    public virtual Task<LanStatus> GetLanStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new LanStatus(false, null, [], null));

    public virtual Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new PairingCode("000000", DateTimeOffset.UtcNow.AddMinutes(5)));

    public virtual Task<PairedDevice?> ClaimPairingAsync(string code, string? deviceName, CancellationToken cancellationToken = default) =>
        Task.FromResult<PairedDevice?>(null);

    public virtual Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DeviceInfo>>([]);

    public virtual Task<bool> RemoveDeviceAsync(long deviceId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public virtual Task<DeviceInfo?> GetThisDeviceAsync(CancellationToken cancellationToken = default) => Task.FromResult<DeviceInfo?>(null);

    public virtual Task<IngestionStatus> GetIngestionStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IngestionStatus>(new Idle(0, 0, 0));

    public virtual async IAsyncEnumerable<IngestionStatus?> WatchIngestionAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }
}
