using System.Globalization;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Inference.Npu;

/// <summary>
/// Whether the person at this computer has accepted Qualcomm's licence for the NPU's
/// software, and when. One small file in the engine's data folder. Without it the engine
/// asks Windows ML for nothing, even if another program has already had the software
/// installed.
/// </summary>
internal sealed class NpuConsent(CatalogOptions catalog)
{
    private readonly string _path = Path.Combine(catalog.DataDirectory, "npu-licence-accepted.txt");

    /// <summary>When it was accepted; null when it has not been, or the note cannot be read.</summary>
    public DateTimeOffset? AcceptedAt()
    {
        try
        {
            return DateTimeOffset.TryParse(File.ReadAllText(_path).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)
                ? when
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Accept(DateTimeOffset when)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, when.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    }

    public void Withdraw() => File.Delete(_path);
}
