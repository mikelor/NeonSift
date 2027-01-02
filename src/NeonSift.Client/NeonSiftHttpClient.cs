using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>Talks to the engine's HTTP API. The <see cref="HttpClient"/> supplies the base address.</summary>
/// <param name="http">Supplies the engine's base address.</param>
/// <param name="thumbnailBase">
/// Where a browser loads thumbnails from, ending in a slash. Leave null when the browser can
/// reach the engine itself; a host that forwards thumbnails passes its own path, for example
/// <c>thumbs/</c>.
/// </param>
/// <param name="mapTileBase">The same for the map's pictures, for example <c>map/tiles/</c>.</param>
public sealed class NeonSiftHttpClient(HttpClient http, string? thumbnailBase = null, string? mapTileBase = null) : INeonSiftClient
{
    private static readonly TimeSpan s_firstRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_maxRetryDelay = TimeSpan.FromSeconds(15);

    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/system", NeonSiftJsonContext.Default.SystemInfo, cancellationToken)
            .ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty system description.");

    public async Task<NpuSetup> GetNpuSetupAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/system/npu", NeonSiftJsonContext.Default.NpuSetup, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty NPU status.");

    public Task<NpuSetup> AcceptNpuLicenseAsync(CancellationToken cancellationToken = default) =>
        ChangeNpuAsync(HttpMethod.Post, cancellationToken);

    public Task<NpuSetup> WithdrawNpuLicenseAsync(CancellationToken cancellationToken = default) =>
        ChangeNpuAsync(HttpMethod.Delete, cancellationToken);

    private async Task<NpuSetup> ChangeNpuAsync(HttpMethod method, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, "api/v1/system/npu");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.NpuSetup, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned an empty NPU status.");
    }

    public async Task<MapSetup> GetMapAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/map", NeonSiftJsonContext.Default.MapSetup, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty map status.");

    public Task<MapSetup> TurnMapOnAsync(CancellationToken cancellationToken = default) => ChangeMapAsync(HttpMethod.Post, "api/v1/map", body: null, cancellationToken);

    public Task<MapSetup> TurnMapOffAsync(CancellationToken cancellationToken = default) => ChangeMapAsync(HttpMethod.Delete, "api/v1/map", body: null, cancellationToken);

    public Task<MapSetup> UseMapServerAsync(MapServerChoice? server, CancellationToken cancellationToken = default) => server is null
        ? ChangeMapAsync(HttpMethod.Delete, "api/v1/map/server", body: null, cancellationToken)
        : ChangeMapAsync(HttpMethod.Put, "api/v1/map/server", JsonContent.Create(server, NeonSiftJsonContext.Default.MapServerChoice), cancellationToken);

    public async Task<byte[]?> GetMapTileAsync(int zoom, int x, int y, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(
            string.Create(CultureInfo.InvariantCulture, $"api/v1/map/tiles/{zoom}/{x}/{y}"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable or HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<MapSetup> ChangeMapAsync(HttpMethod method, string path, HttpContent? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body };
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.MapSetup, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned an empty map status.");
    }

    public async Task<ModelSetup> GetModelSetupAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/system/model", NeonSiftJsonContext.Default.ModelSetup, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty model status.");

    public Task<ModelSetup> DownloadModelAsync(CancellationToken cancellationToken = default) =>
        ChangeModelAsync(HttpMethod.Post, cancellationToken);

    public Task<ModelSetup> DeclineModelAsync(CancellationToken cancellationToken = default) =>
        ChangeModelAsync(HttpMethod.Delete, cancellationToken);

    private async Task<ModelSetup> ChangeModelAsync(HttpMethod method, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, "api/v1/system/model");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ModelSetup, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned an empty model status.");
    }

    public async Task<IReadOnlyList<VolumeInfo>> GetVolumesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/volumes", NeonSiftJsonContext.Default.IReadOnlyListVolumeInfo, cancellationToken)
            .ConfigureAwait(false) ?? [];

    public async Task<IReadOnlyList<RootInfo>> GetRootsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/roots", NeonSiftJsonContext.Default.IReadOnlyListRootInfo, cancellationToken)
            .ConfigureAwait(false) ?? [];

    public async Task<RootInfo> AddRootAsync(string path, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/roots", new AddRootRequest(path), NeonSiftJsonContext.Default.AddRootRequest, cancellationToken).ConfigureAwait(false);

        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);

        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.RootInfo, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned an empty root.");
    }

    public async Task<FolderWatching> GetFolderWatchingAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/roots/watching", NeonSiftJsonContext.Default.FolderWatching, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine did not say whether it watches the folders.");

    public async Task<FolderWatching> TurnFolderWatchingAsync(bool on, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(on ? HttpMethod.Post : HttpMethod.Delete, "api/v1/roots/watching");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.FolderWatching, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine did not say whether it watches the folders.");
    }

    public async Task<bool> RemoveRootAsync(long rootId, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/roots/{rootId}"), cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<LanStatus> GetLanStatusAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/lan", NeonSiftJsonContext.Default.LanStatus, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty LAN status.");

    public async Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync("api/v1/pairing/codes", content: null, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.PairingCode, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned an empty pairing code.");
    }

    public async Task<PairedDevice?> ClaimPairingAsync(string code, string? deviceName, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/pairing/claim", new ClaimPairingRequest(code, deviceName), NeonSiftJsonContext.Default.ClaimPairingRequest, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.PairedDevice, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/devices", NeonSiftJsonContext.Default.IReadOnlyListDeviceInfo, cancellationToken)
            .ConfigureAwait(false) ?? [];

    public async Task<bool> RemoveDeviceAsync(long deviceId, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/devices/{deviceId}"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<DeviceInfo?> GetThisDeviceAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/v1/devices/me", cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.DeviceInfo, cancellationToken).ConfigureAwait(false);
    }

    public Task StartScanAsync(CancellationToken cancellationToken = default) => PostAsync("api/v1/ingestion/scan", cancellationToken);

    public Task CancelScanAsync(CancellationToken cancellationToken = default) => PostAsync("api/v1/ingestion/cancel", cancellationToken);

    public async Task<AssetPage> GetAssetsAsync(int skip = 0, int take = 100, PhotoFilter? filter = null, CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/assets?skip={skip}&take={take}{Query(filter)}"),
            NeonSiftJsonContext.Default.AssetPage,
            cancellationToken).ConfigureAwait(false)
        is { } page ? WentByPlace(page, filter, page.ByPlace) : throw new InvalidOperationException("The engine returned an empty page.");

    public async Task<AssetIdPage> GetAssetIdsBetweenAsync(long from, long to, int skip, int take, PhotoFilter? filter = null, CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/assets/ids?from={from}&to={to}&skip={skip}&take={take}{Query(filter)}"),
            NeonSiftJsonContext.Default.AssetIdPage,
            cancellationToken).ConfigureAwait(false)
        is { } page ? WentByPlace(page, filter, page.ByPlace) : throw new InvalidOperationException("The engine returned no identifiers.");

    public async Task<IReadOnlyList<AssetInfo>> GetAssetsByIdAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        var batch = await http.GetFromJsonAsync(
            "api/v1/assets/batch?id=" + string.Join("&id=", ids.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            NeonSiftJsonContext.Default.AssetBatch,
            cancellationToken).ConfigureAwait(false);
        return batch?.Assets ?? throw new InvalidOperationException("The engine returned no photos.");
    }

    public async Task<IReadOnlyList<AlbumInfo>> GetAlbumsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/albums", NeonSiftJsonContext.Default.IReadOnlyListAlbumInfo, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned no albums.");

    public async Task<AlbumInfo> CreateAlbumAsync(string name, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/albums", new AlbumNameRequest(name), NeonSiftJsonContext.Default.AlbumNameRequest, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.AlbumInfo, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned an empty album.");
    }

    public async Task<AlbumInfo?> RenameAlbumAsync(long albumId, string name, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/albums/{albumId}"),
            new AlbumNameRequest(name), NeonSiftJsonContext.Default.AlbumNameRequest, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.AlbumInfo, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAlbumAsync(long albumId, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/albums/{albumId}"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public Task<AlbumPhotosResult?> AddToAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        ChangeAlbumAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/albums/{albumId}/photos"), assetIds, cancellationToken);

    public Task<AlbumPhotosResult?> RemoveFromAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default) =>
        ChangeAlbumAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/albums/{albumId}/photos/remove"), assetIds, cancellationToken);

    private async Task<AlbumPhotosResult?> ChangeAlbumAsync(string address, IReadOnlyList<long> assetIds, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(
            address, new AlbumPhotosRequest(assetIds), NeonSiftJsonContext.Default.AlbumPhotosRequest, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.AlbumPhotosResult, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TagInfo>> GetTagsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/tags", NeonSiftJsonContext.Default.IReadOnlyListTagInfo, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned no tags.");

    public async Task<IReadOnlyList<TagInfo>> GetTagsOfAsync(IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/tags/of", new TagPhotosRequest(assetIds), NeonSiftJsonContext.Default.TagPhotosRequest, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.IReadOnlyListTagInfo, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned no tags.");
    }

    public async Task<TagPhotosResult> TagAsync(string name, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/tags/photos", new TagPhotosRequest(assetIds, name), NeonSiftJsonContext.Default.TagPhotosRequest, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.TagPhotosResult, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned nothing for a tag.");
    }

    public async Task<TagPhotosResult?> UntagAsync(long tagId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/tags/{tagId}/photos/remove"),
            new TagPhotosRequest(assetIds), NeonSiftJsonContext.Default.TagPhotosRequest, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.TagPhotosResult, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TagInfo?> RenameTagAsync(long tagId, string name, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/tags/{tagId}"),
            new TagNameRequest(name), NeonSiftJsonContext.Default.TagNameRequest, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.TagInfo, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteTagAsync(long tagId, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/tags/{tagId}"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<string> ExportKeepAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/v1/keep/export", cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<KeepImportResult> ImportKeepAsync(string file, CancellationToken cancellationToken = default)
    {
        using var content = new StringContent(file, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync("api/v1/keep/import", content, cancellationToken).ConfigureAwait(false);
        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.KeepImportResult, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned nothing for the file.");
    }

    public async Task<MapGroups> GetMapGroupsAsync(MapView view, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/map/groups", view, NeonSiftJsonContext.Default.MapView, cancellationToken).ConfigureAwait(false);
        try
        {
            await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Forbidden)
        {
            // There is no such thing to ask it, or none it knows a paired device may ask. This one always says why it refuses.
            throw TooOld();
        }

        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.MapGroups, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned no groups.");
    }

    // An engine from before areas skips what it does not know of a filter, and its answer is photos from everywhere.
    private static T WentByPlace<T>(T answer, PhotoFilter? filter, bool wentByPlace) =>
        filter is { IsByPlace: true } && !wentByPlace ? throw TooOld() : answer;

    private static NeonSiftApiException TooOld() =>
        new(new ApiError("engine_too_old", "The NeonSift on the computer is older than this app and cannot show photos by where they were taken. Update NeonSift there."));

    private static string Query(PhotoFilter? filter)
    {
        if (filter is null)
        {
            return string.Empty;
        }

        var query = new System.Text.StringBuilder();
        void Add(string name, string? value)
        {
            if (value is not null)
            {
                query.Append('&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
            }
        }

        static string? Day(DateOnly? day) => day?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        // A name given more than once is a list to the engine.
        foreach (var volume in filter.Volumes)
        {
            Add("volumeId", volume.ToString("D"));
        }

        Add("folder", filter.Folder);
        foreach (var camera in filter.Cameras)
        {
            Add("camera", camera);
        }

        foreach (var type in filter.FileTypes)
        {
            Add("fileType", type);
        }

        Add("capturedFrom", Day(filter.CapturedFrom));
        Add("capturedTo", Day(filter.CapturedTo));
        Add("album", filter.Album?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var tag in filter.Tags)
        {
            Add("tag", tag.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (filter.Area is { } area)
        {
            foreach (var (name, degrees) in new[] { ("west", area.West), ("south", area.South), ("east", area.East), ("north", area.North) })
            {
                Add(name, degrees.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        Add("group", filter.Group);

        return query.ToString();
    }

    public async Task<FilterChoices> GetFilterChoicesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/assets/filters", NeonSiftJsonContext.Default.FilterChoices, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned no filter choices.");

    public async Task<DuplicatePage> GetDuplicatesAsync(int skip = 0, int take = 50, CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/duplicates?skip={skip}&take={take}"), NeonSiftJsonContext.Default.DuplicatePage, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned no page of duplicates.");

    public async Task<IReadOnlyList<string>> GetSubfoldersAsync(Guid volumeId, string? folder, CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync(
            $"api/v1/assets/folders?volumeId={volumeId:D}&folder={Uri.EscapeDataString(folder ?? string.Empty)}",
            NeonSiftJsonContext.Default.IReadOnlyListString,
            cancellationToken).ConfigureAwait(false) ?? [];

    public async Task<AssetDetail?> GetAssetAsync(long assetId, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/assets/{assetId}"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.AssetDetail, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/search", request, NeonSiftJsonContext.Default.SearchRequest, cancellationToken).ConfigureAwait(false);

        await ThrowIfRefusedAsync(response, cancellationToken).ConfigureAwait(false);

        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.SearchResponse, cancellationToken).ConfigureAwait(false) is { } found
            ? WentByPlace(found, request.Filter, found.ByPlace)
            : throw new InvalidOperationException("The engine returned an empty search result.");
    }

    public string GetThumbnailUrl(string key)
    {
        // Keys are hex digits, an underscore and a size name; escaping is for anything else
        // that might be passed by mistake.
        var escaped = Uri.EscapeDataString(key);
        return thumbnailBase is not null
            ? thumbnailBase + escaped
            : new Uri(http.BaseAddress ?? throw new InvalidOperationException("The engine address is not set."), $"api/v1/thumbs/{escaped}").ToString();
    }

    public string GetMapTileUrls() =>
        (mapTileBase ?? new Uri(http.BaseAddress ?? throw new InvalidOperationException("The engine address is not set."), "api/v1/map/tiles/").ToString()) + MapTileAddress.Pattern;

    public async Task<IngestionStatus> GetIngestionStatusAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/ingestion/status", NeonSiftJsonContext.Default.IngestionStatus, cancellationToken)
            .ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty ingestion status.");

    public async IAsyncEnumerable<IngestionStatus?> WatchIngestionAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var delay = s_firstRetryDelay;

        while (!cancellationToken.IsCancellationRequested)
        {
            var lost = false;
            var events = ReadEventsAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    try
                    {
                        if (!await events.MoveNextAsync().ConfigureAwait(false))
                        {
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException && !cancellationToken.IsCancellationRequested)
                    {
                        // The engine is restarting or the network dropped. Connect again below.
                        lost = true;
                        break;
                    }

                    delay = s_firstRetryDelay;
                    yield return events.Current;
                }
            }
            finally
            {
                await events.DisposeAsync().ConfigureAwait(false);
            }

            if (lost)
            {
                yield return null;
            }

            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }

            delay = delay * 2 < s_maxRetryDelay ? delay * 2 : s_maxRetryDelay;
        }
    }

    /// <summary>One connection to the event stream, until the server closes it.</summary>
    private async IAsyncEnumerable<IngestionStatus> ReadEventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/ingestion/events");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var parser = SseParser.Create(
                stream,
                static (_, data) => JsonSerializer.Deserialize(data, NeonSiftJsonContext.Default.IngestionStatus));

            await foreach (var item in parser.EnumerateAsync(cancellationToken).ConfigureAwait(false))
            {
                if (item.Data is { } status)
                {
                    yield return status;
                }
            }
        }
    }

    /// <summary>Turns a refusal into the engine's own words when it sent any, and into the status code otherwise.</summary>
    private static async Task ThrowIfRefusedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        ApiError? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // Not an error body of ours (a proxy, an older engine): fall through to the status code.
        }

        if (error is { Code: not null, Message: not null })
        {
            throw new NeonSiftApiException(error);
        }

        response.EnsureSuccessStatusCode();
    }

    private async Task PostAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(path, content: null, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}
