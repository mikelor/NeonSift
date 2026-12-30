using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.EngineHost;

namespace NeonSift.WindowsApp.Services;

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
    private bool _saidLookFailed;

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
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Anything else (an answer that could not be read, say) is one look
                    // lost, not the end of looking: said once in the log, and tried again.
                    if (!_saidLookFailed)
                    {
                        _saidLookFailed = true;
                        LogLookFailed(ex);
                    }
                }
            }
            while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    private void Compare(IReadOnlyList<VolumeInfo> volumes)
    {
        var arrived = DriveArrivals.Arrived(_online, volumes);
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
        // Canceled and left for the collector: the watch may still be on this token for a
        // moment, and disposing it under the watch would throw there.
        _stopping.Cancel();
        if (_registered)
        {
            AppNotificationManager.Default.Unregister();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Looking for newly connected drives failed; it will be tried again, and this is said once")]
    private partial void LogLookFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "A notification about a connected drive could not be shown")]
    private partial void LogNotNotified(Exception exception);
}
