using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NeonSift.EngineHost;
using NeonSift.UI.Services;
using Windows.Storage.Pickers;

namespace NeonSift.Maui.Services;

/// <summary>The folder dialog and Explorer, for the screens that ask through <see cref="IHostShell"/>.</summary>
internal sealed partial class WindowsShell(ILogger<WindowsShell> logger, HostSettings? settings = null, EngineSupervisor? supervisor = null) : IHostShell
{
    // Only where this app started the engine: an engine the AppHost started is the AppHost's to configure.
    public bool? LanAccess => settings is not null && supervisor is not null ? settings.LanAccess : null;

    public Task<string?> SetLanAccessAsync(bool on, CancellationToken cancellationToken = default)
    {
        if (settings is null || supervisor is null)
        {
            return Task.FromResult<string?>("NeonSift was started by another program here, and that program decides this.");
        }

        try
        {
            if (settings.LanAccess != on)
            {
                settings.SetLanAccess(on);
                LogLanAccess(on);

                // The engine reads the switch only when it starts.
                supervisor.Restart();
            }

            return Task.FromResult<string?>(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSettingNotKept(ex);
            return Task.FromResult<string?>($"The setting could not be saved: {ex.Message}");
        }
    }

    // Only where this app started the engine, as above.
    public bool CanRestartEngine => supervisor is not null;

    public Task<string?> RestartEngineAsync(CancellationToken cancellationToken = default)
    {
        if (supervisor is null)
        {
            return Task.FromResult<string?>("NeonSift was started by another program here, and that program starts the engine.");
        }

        LogRestartAsked();
        supervisor.Restart();
        return Task.FromResult<string?>(null);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A screen asked for the engine to be started again")]
    private partial void LogRestartAsked();

    [LoggerMessage(Level = LogLevel.Information, Message = "Access from other devices set to {On}; the engine is being started again")]
    private partial void LogLanAccess(bool on);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setting for access from other devices could not be saved")]
    private partial void LogSettingNotKept(Exception exception);

    public async Task<string?> PickFolderAsync(CancellationToken cancellationToken = default)
    {
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window)
        {
            return null;
        }

        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");

        // A desktop app has to say which window the dialog belongs to.
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));

        var folder = await picker.PickSingleFolderAsync().AsTask(cancellationToken).ConfigureAwait(true);
        return folder?.Path;
    }

    public Task<string?> RevealAsync(string path, CancellationToken cancellationToken = default)
    {
        // A full local or share path and nothing else: this becomes part of a command line.
        if (RevealPaths.Normalize(path) is not { } full)
        {
            return Task.FromResult<string?>("That is not a path Explorer can be shown.");
        }

        path = full;
        if (!File.Exists(path))
        {
            return Task.FromResult<string?>("The file is not there any more. It may have been moved or renamed since the last scan.");
        }

        try
        {
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            return Task.FromResult<string?>(null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            LogNotRevealed(ex);
            return Task.FromResult<string?>("Explorer could not be opened.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Explorer could not be started to show a file")]
    private partial void LogNotRevealed(Exception exception);
}
