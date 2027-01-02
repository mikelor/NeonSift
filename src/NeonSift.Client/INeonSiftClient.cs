using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>
/// The only way UI code talks to the engine. Implementations decide whether the engine
/// is on this machine or across the network.
/// </summary>
public interface INeonSiftClient
{
    Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>Where the search model stands on the engine's machine.</summary>
    Task<ModelSetup> GetModelSetupAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The person at the engine's computer asks for the search model, and the engine starts
    /// downloading it. Answers at once; follow it with <see cref="GetModelSetupAsync"/>.
    /// </summary>
    /// <exception cref="NeonSiftApiException">The caller is not the owner at the engine's own machine.</exception>
    Task<ModelSetup> DownloadModelAsync(CancellationToken cancellationToken = default);

    /// <summary>"Not now": stops a download that is running and has the app stop bringing the model up by itself.</summary>
    /// <exception cref="NeonSiftApiException">The caller is not the owner at the engine's own machine.</exception>
    Task<ModelSetup> DeclineModelAsync(CancellationToken cancellationToken = default);

    /// <summary>Where the Snapdragon NPU stands on the engine's machine.</summary>
    Task<NpuSetup> GetNpuSetupAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The person at the engine's computer accepts Qualcomm's license for the NPU's software,
    /// and Windows is asked to install it. Answers at once; follow it with <see cref="GetNpuSetupAsync"/>.
    /// </summary>
    /// <exception cref="NeonSiftApiException">Asked from somewhere other than the engine's machine.</exception>
    Task<NpuSetup> AcceptNpuLicenseAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes that acceptance back. The NPU is not used from the next start.</summary>
    /// <exception cref="NeonSiftApiException">Asked from somewhere other than the engine's machine.</exception>
    Task<NpuSetup> WithdrawNpuLicenseAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether the map is on, whose its pictures are, and why they are missing when they are.</summary>
    Task<MapSetup> GetMapAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The person at the engine's computer agrees to the map's pictures being fetched from
    /// the server <see cref="GetMapAsync"/> names, having been told what it is sent.
    /// </summary>
    /// <exception cref="NeonSiftApiException">Asked from somewhere other than the engine's machine, or it could not be written down (<c>not_saved</c>) and the map stays off.</exception>
    Task<MapSetup> TurnMapOnAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes that back: nothing more is asked of the server, and the pictures kept are deleted.</summary>
    /// <exception cref="NeonSiftApiException">Asked from somewhere other than the engine's machine, or it is off but that could not be written down (<c>not_saved</c>).</exception>
    Task<MapSetup> TurnMapOffAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Has the map's pictures come from another server; null is OpenStreetMap's. The map is then
    /// off until the person has been asked about that one (<see cref="TurnMapOnAsync"/>).
    /// </summary>
    /// <exception cref="NeonSiftApiException">The address cannot be used (<c>invalid_server</c>), it could not be written down (<c>not_saved</c>), or it was asked from somewhere other than the engine's machine.</exception>
    Task<MapSetup> UseMapServerAsync(MapServerChoice? server, CancellationToken cancellationToken = default);

    /// <summary>
    /// One picture of the map, or null when there is none to be had for now: the map is off, or its
    /// server gives none. <see cref="GetMapAsync"/> then says which, and why.
    /// </summary>
    Task<byte[]?> GetMapTileAsync(int zoom, int x, int y, CancellationToken cancellationToken = default);

    /// <summary>
    /// The photos of a view of the map, in groups. To open a group of the library, ask for its photos with
    /// <see cref="PhotoFilter.Group"/>; one of a search says itself which of the hits it holds.
    /// </summary>
    /// <exception cref="NeonSiftApiException">The view cannot be shown (<c>invalid_view</c>), or the engine is older than the map (<c>engine_too_old</c>).</exception>
    Task<MapGroups> GetMapGroupsAsync(MapView view, CancellationToken cancellationToken = default);

    /// <summary>Every volume the catalog knows, online or not.</summary>
    Task<IReadOnlyList<VolumeInfo>> GetVolumesAsync(CancellationToken cancellationToken = default);

    /// <summary>The folders the engine watches.</summary>
    Task<IReadOnlyList<RootInfo>> GetRootsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the engine to watch a folder on the engine's machine and scan it. Adding the same
    /// folder twice returns the existing root.
    /// </summary>
    /// <exception cref="NeonSiftApiException">The engine refused the folder.</exception>
    Task<RootInfo> AddRootAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Stops watching a folder and drops its photos from the catalog. Files are not touched.</summary>
    /// <returns>False when there is no such root.</returns>
    Task<bool> RemoveRootAsync(long rootId, CancellationToken cancellationToken = default);

    /// <summary>Whether the engine keeps watch on those folders. Only the owner's own apps may ask.</summary>
    Task<FolderWatching> GetFolderWatchingAsync(CancellationToken cancellationToken = default);

    /// <summary>Turns that on or off, at once and for later starts. Off, the folders are still scanned: at start, every few minutes and when asked.</summary>
    /// <exception cref="NeonSiftApiException">Not asked from the engine's own computer, or the choice could not be kept.</exception>
    Task<FolderWatching> TurnFolderWatchingAsync(bool on, CancellationToken cancellationToken = default);

    /// <summary>Asks for a scan of every watched folder. Returns once the request is accepted.</summary>
    Task StartScanAsync(CancellationToken cancellationToken = default);

    /// <summary>Stops the scan in progress. Work already stored is kept.</summary>
    Task CancelScanAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// A page of the catalog, or of the photos <paramref name="filter"/> lets through, newest
    /// first. The engine caps <paramref name="take"/> at 500.
    /// </summary>
    Task<AssetPage> GetAssetsAsync(int skip = 0, int take = 100, PhotoFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The identifiers of the photos of that same list from one photo to another, both included
    /// and in the list's order, wherever the two are in it now. <paramref name="skip"/> counts
    /// within the stretch. The engine caps <paramref name="take"/> at <see cref="AssetIdPage.MaxIds"/>.
    /// </summary>
    Task<AssetIdPage> GetAssetIdsBetweenAsync(long from, long to, int skip, int take, PhotoFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Photos by their identifiers, in the order asked; one the library does not hold is left
    /// out. The engine answers for at most <see cref="AssetBatch.MaxIds"/> at once.
    /// </summary>
    Task<IReadOnlyList<AssetInfo>> GetAssetsByIdAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default);

    /// <summary>The cameras and file types there are photos of.</summary>
    Task<FilterChoices> GetFilterChoicesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// A page of the groups of files whose contents are identical, those that take the most
    /// extra space first. The engine caps <paramref name="take"/> at 200 groups. Only for the
    /// owner: a paired device is refused.
    /// </summary>
    Task<DuplicatePage> GetDuplicatesAsync(int skip = 0, int take = 50, CancellationToken cancellationToken = default);

    /// <summary>The names of the folders directly inside a folder that hold photos, or have some below them.</summary>
    /// <param name="folder">Relative to the volume; null or empty for its top level.</param>
    Task<IReadOnlyList<string>> GetSubfoldersAsync(Guid volumeId, string? folder, CancellationToken cancellationToken = default);

    /// <summary>Every album, by name. The photos of one are <see cref="GetAssetsAsync"/> with <see cref="PhotoFilter.Album"/>.</summary>
    Task<IReadOnlyList<AlbumInfo>> GetAlbumsAsync(CancellationToken cancellationToken = default);

    /// <summary>Makes an album. Only the owner may; a paired device is refused.</summary>
    /// <exception cref="NeonSiftApiException">The name cannot be an album's (<c>invalid_name</c>), or an album has it already (<c>name_taken</c>).</exception>
    Task<AlbumInfo> CreateAlbumAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Gives an album another name. Null when there is no such album.</summary>
    /// <exception cref="NeonSiftApiException">As for <see cref="CreateAlbumAsync"/>.</exception>
    Task<AlbumInfo?> RenameAlbumAsync(long albumId, string name, CancellationToken cancellationToken = default);

    /// <summary>Deletes an album. No photo and no file is touched. False when there was no such album.</summary>
    Task<bool> DeleteAlbumAsync(long albumId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts photos in an album, at most <see cref="AlbumPhotosRequest.MaxPhotos"/> in one
    /// request; one that is in it already stays in it once. Null when there is no such album.
    /// </summary>
    Task<AlbumPhotosResult?> AddToAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default);

    /// <summary>Takes photos out of an album; they and their files stay as they are. Null when there is no such album.</summary>
    Task<AlbumPhotosResult?> RemoveFromAlbumAsync(long albumId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every album and tag as a file's text (<see cref="KeepFile"/>, JSON), to be saved where
    /// the person says. Only from the machine the engine runs on.
    /// </summary>
    Task<string> ExportKeepAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads such a file's text back in. Nothing the library has is removed or renamed, and
    /// reading the same file again adds nothing. Only from the machine the engine runs on.
    /// </summary>
    /// <exception cref="NeonSiftApiException">The text is not such a file, or something in it is wrong (<c>invalid_file</c>); nothing was read in.</exception>
    Task<KeepImportResult> ImportKeepAsync(string file, CancellationToken cancellationToken = default);

    /// <summary>Every tag, by name. The photos of one are <see cref="GetAssetsAsync"/> with <see cref="PhotoFilter.Tags"/>; a photo's own tags are in <see cref="AssetDetail.Tags"/>.</summary>
    Task<IReadOnlyList<TagInfo>> GetTagsAsync(CancellationToken cancellationToken = default);

    /// <summary>The tags on some photos, at most <see cref="TagPhotosRequest.MaxPhotos"/>, each with how many of those photos it is on. The owner's only.</summary>
    Task<IReadOnlyList<TagInfo>> GetTagsOfAsync(IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a tag on photos, at most <see cref="TagPhotosRequest.MaxPhotos"/> in one call. The
    /// tag is made if there is none of that name, whatever the case of its letters. The owner's only.
    /// </summary>
    /// <exception cref="NeonSiftApiException">The word cannot be a tag (<c>invalid_name</c>).</exception>
    Task<TagPhotosResult> TagAsync(string name, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default);

    /// <summary>Takes a tag off photos. A tag taken off its last photo is gone. Null when there is no such tag. The owner's only.</summary>
    Task<TagPhotosResult?> UntagAsync(long tagId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default);

    /// <summary>Gives a tag another name on every photo. Null when there is no such tag. The owner's only.</summary>
    /// <exception cref="NeonSiftApiException">The word cannot be a tag (<c>invalid_name</c>), or another tag is that word (<c>name_taken</c>).</exception>
    Task<TagInfo?> RenameTagAsync(long tagId, string name, CancellationToken cancellationToken = default);

    /// <summary>Removes a tag from every photo. No photo and no file is touched. False when there is no such tag. The owner's only.</summary>
    Task<bool> DeleteTagAsync(long tagId, CancellationToken cancellationToken = default);

    /// <summary>One photo with the detail the inspector shows, or null when there is no such photo.</summary>
    Task<AssetDetail?> GetAssetAsync(long assetId, CancellationToken cancellationToken = default);

    /// <summary>Finds photos by words or by likeness to another photo, best first.</summary>
    /// <exception cref="NeonSiftApiException">
    /// The engine could not run the search and says why: <c>invalid_query</c>,
    /// <c>search_unavailable</c> (no model, or no text half), <c>asset_not_found</c>, <c>not_searchable</c>.
    /// </exception>
    Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The address an <c>&lt;img&gt;</c> can load a thumbnail from. UI code never builds engine
    /// addresses itself: where the picture comes from depends on the host (the web host serves
    /// it from its own origin; a host on the engine's machine may point straight at the engine).
    /// </summary>
    /// <param name="key">A <see cref="AssetInfo.ThumbnailKey"/> or <see cref="AssetInfo.PreviewKey"/>.</param>
    string GetThumbnailUrl(string key);

    /// <summary>
    /// Where a page gets the map's pictures: an address with <see cref="MapTileAddress.Pattern"/> in place of the
    /// three numbers. Always the engine, or what stands between it and the page, and never the map's server.
    /// </summary>
    string GetMapTileUrls();

    Task<IngestionStatus> GetIngestionStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The current ingestion status, then every change. Reconnects by itself when the
    /// connection drops; ends only when <paramref name="cancellationToken"/> is canceled.
    /// A null item means the connection to the engine was lost and is being retried; the
    /// next status means it is back.
    /// </summary>
    IAsyncEnumerable<IngestionStatus?> WatchIngestionAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether the engine can be reached from other devices, and how. For the engine's own machine.</summary>
    Task<LanStatus> GetLanStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Makes a new pairing code; any earlier one stops working. For the engine's own machine.</summary>
    Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken = default);

    /// <summary>Pairs a device with a code. Needs no token: the code is what is judged.</summary>
    /// <returns>The device and its token, or null when the code was refused (wrong, used or run out).</returns>
    Task<PairedDevice?> ClaimPairingAsync(string code, string? deviceName, CancellationToken cancellationToken = default);

    /// <summary>The paired devices, newest first. For the engine's own machine.</summary>
    Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes a device's access away. For the engine's own machine.</summary>
    /// <returns>False when there is no such paired device.</returns>
    Task<bool> RemoveDeviceAsync(long deviceId, CancellationToken cancellationToken = default);

    /// <summary>The device this client is, when it is a paired device; null for anything else, a removed device included.</summary>
    Task<DeviceInfo?> GetThisDeviceAsync(CancellationToken cancellationToken = default);
}

/// <summary>The engine answered a request with an error it could explain.</summary>
public sealed class NeonSiftApiException(ApiError error) : Exception(error.Message)
{
    /// <summary>What the engine said.</summary>
    public ApiError Error { get; } = error;

}
