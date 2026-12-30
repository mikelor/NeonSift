namespace NeonSift.Presentation;

/// <summary>
/// Where the pictures themselves come from: the thumbnail or preview behind a key that the
/// engine gave with a photo. A screen draws them; this is the one way it gets them, so that a
/// test can stand in for the engine here as it does for everything else.
/// </summary>
public interface IPictureSource
{
    /// <summary>The picture's bytes, as the engine keeps them.</summary>
    Task<byte[]> GetAsync(string key, CancellationToken cancellationToken);
}
