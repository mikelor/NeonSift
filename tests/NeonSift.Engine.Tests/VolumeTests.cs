using NeonSift.Engine.Tests.Support;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Tests;

public sealed class VolumeMatcherTests
{
    private const string GuidPath = @"\\?\Volume{11111111-2222-3333-4444-555555555555}\";

    private static readonly VolumeRecord s_card = new(
        Guid.NewGuid(), GuidPath, 0xCAFE_F00D, "HOLIDAY", "exFAT", 64_000_000_000, true, @"E:\", DateTimeOffset.UnixEpoch);

    private static VolumeIdentity Mounted(string? guidPath = GuidPath, uint? serial = 0xCAFE_F00D, string label = "HOLIDAY", long? size = 64_000_000_000) =>
        new(@"F:\", guidPath, serial, label, "exFAT", size, true);

    [Fact]
    public void The_same_volume_in_the_same_slot_matches_even_after_a_rename()
    {
        Assert.Same(s_card, VolumeMatcher.Match(Mounted(label: "RENAMED"), [s_card]));
    }

    [Fact]
    public void A_different_card_in_the_same_reader_is_a_new_volume()
    {
        // Same volume GUID path (it belongs to the reader slot), different serial.
        Assert.Null(VolumeMatcher.Match(Mounted(serial: 0x1234_5678, label: "WEDDING"), [s_card]));
    }

    [Fact]
    public void The_same_volume_on_another_machine_matches_by_serial_label_and_size()
    {
        Assert.Same(s_card, VolumeMatcher.Match(Mounted(guidPath: @"\\?\Volume{99999999-0000-0000-0000-000000000000}\"), [s_card]));
        Assert.Same(s_card, VolumeMatcher.Match(Mounted(guidPath: null), [s_card]));
    }

    [Fact]
    public void A_matching_serial_alone_is_not_enough()
    {
        Assert.Null(VolumeMatcher.Match(Mounted(guidPath: null, label: "OTHER"), [s_card]));
        Assert.Null(VolumeMatcher.Match(Mounted(guidPath: null, size: 32_000_000_000), [s_card]));
    }

    [Fact]
    public void A_volume_without_a_serial_never_matches()
    {
        Assert.Null(VolumeMatcher.Match(Mounted(serial: null), [s_card]));
    }

    [Fact]
    public void Between_clones_the_one_seen_most_recently_wins()
    {
        var clone = s_card with { VolumeId = Guid.NewGuid(), VolumeGuidPath = null, LastSeenUtc = DateTimeOffset.UnixEpoch.AddDays(1) };

        Assert.Same(clone, VolumeMatcher.Match(Mounted(guidPath: null), [s_card with { VolumeGuidPath = null }, clone]));
    }
}

public sealed class RootPathTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Photos")]
    [InlineData(@"..\Photos")]
    [InlineData(@"\Photos")]
    [InlineData(@"C:Photos")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData("//?/C:/Windows")]
    [InlineData("C:\\Win\0dows")]
    public void Paths_that_are_not_plain_and_absolute_are_refused(string? path)
    {
        Assert.Null(RootPath.Canonicalize(path, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void A_folder_that_does_not_exist_is_refused()
    {
        Assert.Null(RootPath.Canonicalize(_folder.Combine("nope"), out var error));
        Assert.Contains("does not exist", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_is_not_a_folder()
    {
        var file = _folder.WriteFile("photo.jpg", seed: 1);

        Assert.Null(RootPath.Canonicalize(file, out _));
    }

    [Fact]
    public void The_stored_spelling_is_the_file_systems_whatever_the_client_typed()
    {
        Directory.CreateDirectory(_folder.Combine(@"Fotos München\2024"));
        var expected = RootPath.Canonicalize(_folder.Combine(@"Fotos München\2024"), out _);

        var typed = _folder.Combine(@"FOTOS MÜNCHEN\.\2023\..\2024\").ToLowerInvariant();

        Assert.NotNull(expected);
        Assert.EndsWith(@"Fotos München\2024", expected, StringComparison.Ordinal);
        Assert.Equal(expected, RootPath.Canonicalize(typed, out _));
    }
}

public sealed class WindowsVolumeProbeTests
{
    [Fact]
    public void The_volume_holding_the_temp_folder_can_be_identified()
    {
        var probe = new SwitchableProbe();

        var volume = probe.Probe(Path.GetTempPath());

        Assert.NotNull(volume);
        Assert.EndsWith(@"\", volume.MountPath, StringComparison.Ordinal);
        Assert.StartsWith(volume.MountPath, Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(volume.SerialNumber);
        Assert.True(volume.TotalSizeBytes > 0);
        Assert.Contains(probe.GetMounted(), mounted => mounted.MountPath.Equals(volume.MountPath, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class VolumeCatalogTests
{
    [Fact]
    public async Task A_volume_first_seen_just_after_a_look_at_the_drives_is_online_at_once()
    {
        var token = TestContext.Current.CancellationToken;
        using var data = new NeonSift.Engine.Tests.Support.TempFolder("neonsift-data");
        using var photos = new NeonSift.Engine.Tests.Support.TempFolder("neonsift-photos");
        await using var database = new NeonSift.Engine.Data.CatalogDatabase(
            new NeonSift.Engine.Data.CatalogOptions(data.Path),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NeonSift.Engine.Data.CatalogDatabase>.Instance);
        var volumes = new VolumeCatalog(database, new NeonSift.Engine.Tests.Support.SwitchableProbe(), TimeProvider.System);

        // A look while the catalog knows no volume, as the monitor takes when the engine starts.
        Assert.Empty(await volumes.GetMountsAsync(token));

        // Then a folder is added, moments later. The earlier look is still fresh, and wrong.
        var canonical = RootPath.Canonicalize(photos.Path, out _)!;
        var (volume, _) = (await volumes.ResolveAsync(canonical, token))!.Value;

        Assert.Contains(volume.VolumeId, (await volumes.GetMountsAsync(token)).Keys);
    }

    [Fact]
    public async Task A_drive_that_does_not_answer_is_away_and_nobody_waits_for_it()
    {
        var token = TestContext.Current.CancellationToken;
        using var data = new NeonSift.Engine.Tests.Support.TempFolder("neonsift-data");
        using var photos = new NeonSift.Engine.Tests.Support.TempFolder("neonsift-photos");
        await using var database = new NeonSift.Engine.Data.CatalogDatabase(
            new NeonSift.Engine.Data.CatalogOptions(data.Path),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NeonSift.Engine.Data.CatalogDatabase>.Instance);
        var probe = new NeonSift.Engine.Tests.Support.SwitchableProbe();
        var volumes = new VolumeCatalog(database, probe, TimeProvider.System);
        var (volume, _) = (await volumes.ResolveAsync(RootPath.Canonicalize(photos.Path, out _)!, token))!.Value;
        Assert.Contains(volume.VolumeId, (await volumes.RefreshMountsAsync(token)).Keys);

        // The share's server goes away: Windows answers nothing about it for most of a minute.
        using var stuck = new ManualResetEventSlim();
        probe.Stuck = stuck;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.DoesNotContain(volume.VolumeId, (await volumes.RefreshMountsAsync(token)).Keys);
        Assert.InRange(watch.Elapsed, VolumeCatalog.LongestLook - TimeSpan.FromSeconds(1), VolumeCatalog.LongestLook + TimeSpan.FromSeconds(10));

        // While that look is still out, the drive is away at once, and is not asked again.
        watch.Restart();
        Assert.DoesNotContain(volume.VolumeId, (await volumes.RefreshMountsAsync(token)).Keys);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"A look took {watch.Elapsed}.");

        // It answers again: the next look finds it.
        probe.Stuck = null;
        stuck.Set();
        for (var tries = 0; !(await volumes.RefreshMountsAsync(token)).ContainsKey(volume.VolumeId); tries++)
        {
            Assert.True(tries < 100, "The drive did not come back.");
            await Task.Delay(50, token);
        }
    }
}
