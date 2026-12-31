namespace NeonSift.Contracts;

/// <summary>One of the files of a group whose contents are identical.</summary>
/// <param name="Asset">The file as the grid lists it. <see cref="AssetInfo.IsVolumeOnline"/> says whether its drive is connected.</param>
/// <param name="VolumeLabel">The label of the volume that holds the file.</param>
/// <param name="Folder">The file's folder relative to the volume; empty for the volume's top level.</param>
/// <param name="FileModifiedUtc">When the file was last changed, as its drive says. Identical files have the same date taken, and not always this one.</param>
public sealed record DuplicateCopy(AssetInfo Asset, string VolumeLabel, string Folder, DateTimeOffset? FileModifiedUtc);

/// <summary>Files taken to be identical, two or more: the same size and the same hash of the whole file.</summary>
/// <param name="FileSizeBytes">The size of each of them.</param>
/// <param name="Copies">The files, by volume and then by path.</param>
public sealed record DuplicateGroup(long FileSizeBytes, IReadOnlyList<DuplicateCopy> Copies);

/// <summary>One page of the groups of identical files, those that take the most extra space first.</summary>
/// <param name="Groups">The groups on this page.</param>
/// <param name="TotalGroups">Groups in the whole catalog.</param>
/// <param name="Skip">How many groups precede this page.</param>
/// <param name="ExtraFiles">Files beyond the first of each group, in the whole catalog.</param>
/// <param name="ExtraBytes">The space those files take.</param>
/// <param name="Revision">
/// Stands for the groups there are, all of them, as this page was read. Two pages with the same
/// revision are pages of one list; with different ones, the groups or their order changed
/// between them, and a page of one does not carry on from a page of the other. It is not
/// a revision of the catalog: a scan that finds no identical file leaves it as it was.
/// </param>
public sealed record DuplicatePage(
    IReadOnlyList<DuplicateGroup> Groups, long TotalGroups, int Skip, long ExtraFiles, long ExtraBytes, string Revision = "")
{
    /// <summary>The most groups a page holds. The engine gives no more, whatever is asked for.</summary>
    public const int MaxGroups = 200;
}
