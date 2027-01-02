using System.Runtime.CompilerServices;
using System.Threading.Channels;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

/// <summary>An engine client over a small library held in memory, with a status stream tests feed by hand.</summary>
internal sealed class LibraryClient : FakeNeonSiftClient
{
    private static readonly Guid s_volume = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public List<AssetInfo> Assets { get; } = [];

    /// <summary>The version the engine gives; null means it does not answer.</summary>
    public string? Version { get; set; }

    public int SystemAsked { get; private set; }

    public override Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        SystemAsked++;
        return Version is { } version
            ? Task.FromResult(new SystemInfo(version, "Windows 11", "Arm64", ".NET 11", true, "none", ["jpeg"], DateTimeOffset.UnixEpoch))
            : base.GetSystemInfoAsync(cancellationToken);
    }

    public FolderWatching Watching { get; set; } = new(IsOn: true, ScanEveryMinutes: 15);

    public int WatchingAsked { get; private set; }

    public override Task<FolderWatching> GetFolderWatchingAsync(CancellationToken cancellationToken = default)
    {
        WatchingAsked++;
        return Task.FromResult(Watching);
    }

    public override Task<FolderWatching> TurnFolderWatchingAsync(bool on, CancellationToken cancellationToken = default) =>
        WatchingRefused is { } error ? throw new NeonSiftApiException(error) : Task.FromResult(Watching = Watching with { IsOn = on });

    public ApiError? WatchingRefused { get; set; }

    public List<RootInfo> Roots { get; } = [];

    public List<VolumeInfo> Volumes { get; } = [];

    public Dictionary<long, AssetDetail> Details { get; } = [];

    /// <summary>What the status stream yields; null means the connection dropped.</summary>
    public Channel<IngestionStatus?> Statuses { get; } = Channel.CreateUnbounded<IngestionStatus?>();

    /// <summary>Every page asked for, as (skip, take).</summary>
    public List<(int Skip, int Take)> Pages { get; } = [];

    public List<string> Added { get; } = [];

    public List<long> Removed { get; } = [];

    public int ScansStarted { get; private set; }

    public int ScansCancelled { get; private set; }

    /// <summary>When set, adding a folder is refused with this.</summary>
    public ApiError? AddError { get; set; }

    /// <summary>When set, listing folders fails as if the engine were down.</summary>
    public bool Unreachable { get; set; }

    /// <summary>When set, the next look at the volumes fails with this, once.</summary>
    public Exception? NextVolumesFailure { get; set; }

    /// <summary>When set, listing photos fails with this until cleared.</summary>
    public Exception? AssetsFailure { get; set; }

    /// <summary>When set, starting a scan fails with this.</summary>
    public Exception? ScanFailure { get; set; }

    public int VolumeLooks { get; private set; }

    /// <summary>A photo with only what a test cares about filled in.</summary>
    public static AssetInfo Photo(
        long id,
        DateTime? capturedAt = null,
        bool thumbnail = true,
        bool online = true,
        bool missing = false,
        string? failure = null,
        int? offsetMinutes = null,
        bool searchable = true) =>
        new(
            id,
            s_volume,
            $"IMG_{id:D4}.jpg",
            "jpeg",
            thumbnail ? $"{id:x32}_grid" : null,
            thumbnail ? $"{id:x32}_preview" : null,
            online,
            missing,
            capturedAt,
            offsetMinutes,
            4000,
            3000,
            "Maker",
            "Maker Model 7",
            null,
            null,
            null,
            failure,
            searchable && thumbnail && failure is null);

    public static RootInfo Root(long id, string path, bool online = true, long photos = 0) =>
        new(id, s_volume, "Pictures", path, online, photos);

    public static VolumeInfo Volume(bool online, DateTimeOffset lastSeen) =>
        new(s_volume, "Pictures", "NTFS", false, online, @"E:\", lastSeen);

    public override Task<AssetPage> GetAssetsAsync(int skip = 0, int take = 100, PhotoFilter? filter = null, CancellationToken cancellationToken = default)
    {
        LastFilter = filter;
        Pages.Add((skip, take));
        if (AssetsFailure is { } failure)
        {
            return Task.FromException<AssetPage>(failure);
        }

        var passing = Passing(filter);
        return Task.FromResult(new AssetPage([.. passing.Skip(skip).Take(take)], passing.Count, skip));
    }

    /// <summary>Every stretch of identifiers asked for, as (skip, take).</summary>
    public List<(int Skip, int Take)> Stretches { get; } = [];

    /// <summary>Awaited before each stretch is answered: to hold the answer back, or to change the library between two.</summary>
    public Func<Task>? BeforeIds { get; set; }

    /// <summary>
    /// Like the engine: from the one photo to the other wherever they are now, no more than
    /// <see cref="AssetIdPage.MaxIds"/> at once, and with a revision that is another one when
    /// the list is.
    /// </summary>
    public override async Task<AssetIdPage> GetAssetIdsBetweenAsync(long from, long to, int skip, int take, PhotoFilter? filter = null, CancellationToken cancellationToken = default)
    {
        Stretches.Add((skip, take));
        if (BeforeIds is { } before)
        {
            await before();
        }

        cancellationToken.ThrowIfCancellationRequested();
        var passing = Passing(filter).Select(asset => asset.AssetId).ToList();
        var revision = passing.Aggregate(17L, (sum, id) => unchecked((sum * 31) + id)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (a, b) = (passing.IndexOf(from), passing.IndexOf(to));
        if (a < 0 || b < 0)
        {
            return new AssetIdPage([], 0, skip, revision, [.. new[] { from, to }.Distinct().Where(id => !passing.Contains(id))]);
        }

        var (first, length) = (Math.Min(a, b), Math.Abs(a - b) + 1);
        return new AssetIdPage([.. passing.Skip(first + skip).Take(Math.Clamp(Math.Min(take, length - skip), 0, AssetIdPage.MaxIds))], length, skip, revision);
    }

    /// <summary>Every asking for photos by identifier.</summary>
    public List<IReadOnlyList<long>> Lookups { get; } = [];

    public override Task<IReadOnlyList<AssetInfo>> GetAssetsByIdAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        Lookups.Add(ids);
        return Task.FromResult<IReadOnlyList<AssetInfo>>(
            [.. ids.Take(AssetBatch.MaxIds).Select(id => Assets.FirstOrDefault(asset => asset.AssetId == id)).OfType<AssetInfo>()]);
    }

    private List<AssetInfo> Passing(PhotoFilter? filter)
    {
        // An album, camera and days are enough to tell a filtered list from the whole; the engine's own tests cover the rest.
        var day = (AssetInfo asset) => asset.CapturedAt is { } taken ? DateOnly.FromDateTime(taken) : (DateOnly?)null;
        return Assets.Where(asset => (filter?.Album is not { } album || (Albums.TryGetValue(album, out var held) && held.Contains(asset.AssetId)))
            && (filter?.Group is not { } group || (MapGroups.Find(one => one.Id == group) is { } asked && MapHolds(asked).Contains(asset.AssetId)))
            && (filter is null || filter.Cameras.Count == 0 || filter.Cameras.Contains(asset.CameraModel ?? ""))
            && (filter?.CapturedFrom is null || day(asset) >= filter.CapturedFrom)
            && (filter?.CapturedTo is null || day(asset) <= filter.CapturedTo)).ToList();
    }

    /// <summary>Whether the map's pictures are on, and whose they are.</summary>
    public MapSetup Map { get; set; } = new(IsOn: false, "tile.example.com", IsOwnServer: false, "© Example contributors", "https://example.com/copyright", MaxZoom: 19);

    /// <summary>The groups on the map, in whatever part of it is asked for.</summary>
    public List<MapGroup> MapGroups { get; } = [];

    /// <summary>Which photos each group has, by its id.</summary>
    public Dictionary<string, long[]> MapPhotos { get; } = [];

    /// <summary>Every view of the map that was asked about.</summary>
    public List<MapView> MapViews { get; } = [];

    /// <summary>When set, what asking for the groups ends in.</summary>
    public Exception? MapFailure { get; set; }

    private long[] MapHolds(MapGroup group) => MapPhotos.GetValueOrDefault(group.Id) ?? [];

    /// <summary>In place of <see cref="Map"/>, when it is asked for.</summary>
    public Func<Task<MapSetup>>? OnGetMap { get; set; }

    public override Task<MapSetup> GetMapAsync(CancellationToken cancellationToken = default) => OnGetMap?.Invoke() ?? Task.FromResult(Map);

    public override Task<MapSetup> TurnMapOnAsync(CancellationToken cancellationToken = default) => Task.FromResult(Map = Map with { IsOn = true });

    public override Task<MapSetup> TurnMapOffAsync(CancellationToken cancellationToken = default) => Task.FromResult(Map = Map with { IsOn = false });

    public override Task<MapGroups> GetMapGroupsAsync(MapView view, CancellationToken cancellationToken = default)
    {
        MapViews.Add(view);
        if (MapFailure is { } failure)
        {
            return Task.FromException<MapGroups>(failure);
        }

        List<MapGroup> groups = view.Photos is { } only
            ? [.. MapGroups.Select(group => (group, held: MapHolds(group).Where(only.Contains).ToArray())).Where(one => one.held.Length > 0).Select(one => one.group with { Count = one.held.Length, Photos = one.held })]
            : [.. MapGroups];
        var placed = groups.Sum(group => group.Count);
        return Task.FromResult(new MapGroups(groups, placed, (view.Photos?.Count ?? Assets.Count) - placed));
    }

    /// <summary>The filter the latest page was asked for with.</summary>
    public PhotoFilter? LastFilter { get; private set; }

    public FilterChoices Choices { get; set; } = new(["Maker Model 7", "Other 1"], ["jpeg", "raw:cr3"]);

    /// <summary>The folders inside a folder, by its path; empty for a volume's top level.</summary>
    public Dictionary<string, string[]> Subfolders { get; } = [];

    public override Task<FilterChoices> GetFilterChoicesAsync(CancellationToken cancellationToken = default) =>
        ChoicesFailure is { } failure ? Task.FromException<FilterChoices>(failure) : Task.FromResult(Choices);

    /// <summary>When set, what asking for the choices ends in.</summary>
    public Exception? ChoicesFailure { get; set; }

    public override Task<IReadOnlyList<string>> GetSubfoldersAsync(Guid volumeId, string? folder, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(Subfolders.GetValueOrDefault(folder ?? string.Empty) ?? []);

    /// <summary>The albums, each with the photos in it. An album not here is one that was deleted.</summary>
    public Dictionary<long, HashSet<long>> Albums { get; } = [];

    /// <summary>What listing the albums answers.</summary>
    public List<AlbumInfo> AlbumList { get; } = [];

    /// <summary>When set, listing the albums fails with this until cleared.</summary>
    public Exception? AlbumsFailure { get; set; }

    public override Task<IReadOnlyList<AlbumInfo>> GetAlbumsAsync(CancellationToken cancellationToken = default) =>
        AlbumsFailure is { } failure ? Task.FromException<IReadOnlyList<AlbumInfo>>(failure) : Task.FromResult<IReadOnlyList<AlbumInfo>>([.. AlbumList]);

    /// <summary>How many photos each request to put in or take out named.</summary>
    public List<int> AlbumRequests { get; } = [];

    public override Task<AlbumPhotosResult?> AddToAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(Change(albumId, assetIds, (album, id) => album.Add(id)));

    public override Task<AlbumPhotosResult?> RemoveFromAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(Change(albumId, assetIds, (album, id) => album.Remove(id)));

    // Like the engine: a photo the library does not hold is counted as not found, in either direction.
    private AlbumPhotosResult? Change(long albumId, IReadOnlyList<long> ids, Func<HashSet<long>, long, bool> change)
    {
        AlbumRequests.Add(ids.Count);
        if (!Albums.TryGetValue(albumId, out var album))
        {
            return null;
        }

        var held = ids.Distinct().Where(id => Assets.Any(asset => asset.AssetId == id)).ToList();
        var changed = held.Count(id => change(album, id));
        return new AlbumPhotosResult(changed, held.Count - changed, ids.Distinct().Count() - held.Count, new AlbumInfo(albumId, "Album", album.Count, null, DateTimeOffset.UnixEpoch));
    }

    /// <summary>Every search asked for, in order.</summary>
    public List<SearchRequest> Searches { get; } = [];

    /// <summary>The tags there are.</summary>
    public List<TagInfo> Tags { get; } = [];

    /// <summary>When set, the tags cannot be listed: an engine older than tags answers so.</summary>
    public Exception? TagsFailure { get; set; }

    /// <summary>When set, the tags are not answered until it is done: an engine that takes a moment.</summary>
    public Task? TagsHeld { get; set; }

    public override async Task<IReadOnlyList<TagInfo>> GetTagsAsync(CancellationToken cancellationToken = default)
    {
        if (TagsHeld is { } held)
        {
            await held.ConfigureAwait(false);
        }

        return TagsFailure is { } failure ? throw failure : [.. Tags];
    }

    /// <summary>When set, answers searches in place of the built-in "everything, in catalog order".</summary>
    public Func<SearchRequest, CancellationToken, Task<SearchResponse>>? OnSearch { get; set; }

    public override Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        Searches.Add(request);
        if (OnSearch is { } answer)
        {
            return answer(request, cancellationToken);
        }

        var hits = Assets
            .Where(asset => asset.AssetId != request.SimilarToAssetId)
            .Take(request.TopK)
            .Select((asset, i) => new SearchHit(asset, 0.9f - (i * 0.01f)))
            .ToList();
        return Task.FromResult(new SearchResponse(hits, Assets.Count, 12.4, "test-model (1)"));
    }

    public override Task<AssetDetail?> GetAssetAsync(long assetId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Details.GetValueOrDefault(assetId));

    public LanStatus Lan { get; set; } = new(false, null, [], null);

    public List<DeviceInfo> Devices { get; } = [];

    public int CodesMade { get; private set; }

    public DateTimeOffset CodeExpires { get; set; } = DateTimeOffset.UtcNow.AddMinutes(5);

    public override Task<LanStatus> GetLanStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(Lan);

    public override Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DeviceInfo>>([.. Devices]);

    public override Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken = default)
    {
        CodesMade++;
        return Task.FromResult(new PairingCode("482913", CodeExpires));
    }

    public override Task<bool> RemoveDeviceAsync(long deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Devices.RemoveAll(device => device.DeviceId == deviceId) > 0);

    public override Task<IReadOnlyList<RootInfo>> GetRootsAsync(CancellationToken cancellationToken = default) =>
        Unreachable
            ? Task.FromException<IReadOnlyList<RootInfo>>(new HttpRequestException("connection refused"))
            : Task.FromResult<IReadOnlyList<RootInfo>>([.. Roots]);

    public override Task<IReadOnlyList<VolumeInfo>> GetVolumesAsync(CancellationToken cancellationToken = default)
    {
        VolumeLooks++;
        if (NextVolumesFailure is { } failure)
        {
            NextVolumesFailure = null;
            return Task.FromException<IReadOnlyList<VolumeInfo>>(failure);
        }

        lock (Volumes)
        {
            return Task.FromResult<IReadOnlyList<VolumeInfo>>([.. Volumes]);
        }
    }

    public override Task<RootInfo> AddRootAsync(string path, CancellationToken cancellationToken = default)
    {
        Added.Add(path);
        if (AddError is { } error)
        {
            return Task.FromException<RootInfo>(new NeonSiftApiException(error));
        }

        var root = Root(Roots.Count + 1, path.TrimStart('D', ':', '\\'));
        Roots.Add(root);
        return Task.FromResult(root);
    }

    public override Task<bool> RemoveRootAsync(long rootId, CancellationToken cancellationToken = default)
    {
        Removed.Add(rootId);
        return Task.FromResult(Roots.RemoveAll(root => root.RootId == rootId) > 0);
    }

    public override Task StartScanAsync(CancellationToken cancellationToken = default)
    {
        ScansStarted++;
        return ScanFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }

    public override Task CancelScanAsync(CancellationToken cancellationToken = default)
    {
        ScansCancelled++;
        return Task.CompletedTask;
    }

    public override async IAsyncEnumerable<IngestionStatus?> WatchIngestionAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var status in Statuses.Reader.ReadAllAsync(cancellationToken))
        {
            yield return status;
        }
    }
}
