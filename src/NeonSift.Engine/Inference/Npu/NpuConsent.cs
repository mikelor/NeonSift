using System.Globalization;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Inference.Npu;

/// <summary>
/// Whether the person at this computer has agreed to use Qualcomm's software for the NPU
/// under Qualcomm's licence, when, and what they were shown. One small file in the engine's
/// data folder. Without it the engine asks Windows ML for nothing, even if another program
/// has already had the software installed.
/// </summary>
internal sealed class NpuConsent(CatalogOptions catalog)
{
    /// <summary>
    /// What the Engine screen showed when the person agreed: that the software is Qualcomm's,
    /// under Qualcomm's licence, whose text is the LICENSE.pdf in Qualcomm's Neural Processing
    /// SDK download, as Microsoft's Windows ML third-party notices say. NeonSift cannot see
    /// Qualcomm change its licence; change this when what the screen says or points to
    /// changes, and everyone is asked again.
    /// </summary>
    public const string TermsShown = "qualcomm-licence-as-named-by-windows-ml-notices-2026-12";

    private readonly string _path = Path.Combine(catalog.DataDirectory, "npu-licence-accepted.txt");

    /// <summary>
    /// When it was accepted; null when it has not been, the note cannot be read, or it was
    /// for terms other than the ones shown now.
    /// </summary>
    public DateTimeOffset? AcceptedAt()
    {
        try
        {
            var lines = File.ReadAllLines(_path);
            return lines is [var time, var terms, ..]
                && terms.Trim() == TermsShown
                && DateTimeOffset.TryParse(time.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)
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
        File.WriteAllLines(_path, [when.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), TermsShown]);
    }

    public void Withdraw() => File.Delete(_path);
}
