using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Maui.Services;

/// <summary>
/// Says so when a drive NeonSift knows is plugged in while the window is not in front. The
/// engine notices the drive and scans it by itself (its volume monitor); this only tells
/// the person that it has, so it asks the engine which volumes are connected and compares.
/// Drives NeonSift has never cataloged are nobody's business here and get no notification.
/// </summary>
internal sealed partial class DriveNotifier(INeonSiftClient client, TimeProvider time, ILogger<DriveNotifier> logger) : IDisposable
{
    private static readonly TimeSpan s_every = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stopping = new();
    private Dictionary<Guid, bool>? _online;
    private bool _registered;

    public void Start() => _ = Task.Run(() => WatchAsync(_stopping.Token));

    private async Task WatchAsync(CancellationToken stopping)
    {
        try
        {
            using var timer = new PeriodicTimer(s_every, time);
            do
            {
                try
                {
                    Compare(await client.GetVolumesAsync(stopping).ConfigureAwait(false));
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !stopping.IsCancellationRequested)
                {
                    // The engine is starting or restarting; the next look tries again.
                }
            }
            while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    /// <summary>The volumes that have just come online, given the latest list. The first list only sets the baseline.</summary>
    internal static List<VolumeInfo> Arrived(Dictionary<Guid, bool>? before, IReadOnlyList<VolumeInfo> now) =>
        before is null ? [] : [.. now.Where(volume => volume.IsOnline && before.TryGetValue(volume.VolumeId, out var was) && !was)];

    private void Compare(IReadOnlyList<VolumeInfo> volumes)
    {
        var arrived = Arrived(_online, volumes);
        _online = volumes.ToDictionary(volume => volume.VolumeId, volume => volume.IsOnline);

        if (arrived.Count > 0 && !SingleInstance.IsInFront())
        {
            Notify(arrived);
        }
    }

    private void Notify(List<VolumeInfo> arrived)
    {
        try
        {
            if (!_registered)
            {
                AppNotificationManager.Default.Register();
                _registered = true;
            }

            var names = string.Join(", ", arrived.Select(volume => volume.Label is { Length: > 0 } label ? $"“{label}”" : volume.MountPath ?? "A drive"));
            var notification = new AppNotificationBuilder()
                .AddText(arrived.Count == 1 ? $"{names} is connected" : $"{names} are connected")
                .AddText("NeonSift is checking it for new and changed photos.")
                .BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
        {
            // Notifications are switched off, or cannot be had without a package identity.
            // The drive is picked up all the same.
            LogNotNotified(ex);
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
        if (_registered)
        {
            AppNotificationManager.Default.Unregister();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A notification about a connected drive could not be shown")]
    private partial void LogNotNotified(Exception exception);
}
