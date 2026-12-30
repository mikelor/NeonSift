using Microsoft.UI.Windowing;
using NeonSift.EngineHost;
using NeonSift.Maui.Services;
using NeonSift.WindowsApp.Services;

namespace NeonSift.Maui.WinUI;

/// <summary>The Windows entry point: one copy per data folder, the engine started with the window and stopped with it.</summary>
public partial class App : MauiWinUIApplication
{
    private bool _closing;

    public App()
    {
        if (!SingleInstance.TryClaim(AppPaths.DataDirectory))
        {
            SingleInstance.ShowTheOther(AppPaths.DataDirectory);
            Environment.Exit(0);
        }

        // WebView2 would keep its profile in a folder beside NeonSift.exe, which fails where
        // the app's folder cannot be written to and leaves browsing data among the program
        // files. It goes with the rest of NeonSift's data. Set before any web view exists.
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(AppPaths.DataDirectory, "webview"));

        InitializeComponent();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        base.OnLaunched(args);

        // Started as the window opens, so the engine is on its way while the page loads.
        Services.GetService<EngineSupervisor>()?.Start();
        Services.GetRequiredService<DriveNotifier>().Start();

        if (Application.Windows.FirstOrDefault()?.Handler?.PlatformView is Microsoft.UI.Xaml.Window window)
        {
            SingleInstance.Own(WinRT.Interop.WindowNative.GetWindowHandle(window));
            WindowIcon.Apply(SingleInstance.OwnWindow);
            window.AppWindow.Closing += OnClosing;
        }
    }

    /// <summary>
    /// Closing the window hides it at once and then gives the engine the time it needs to
    /// finish its writes, before the process ends. Ending the process first would leave the
    /// engine to the job object, which ends it mid-write.
    /// </summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        args.Cancel = true;
        sender.Hide();
        try
        {
            Services.GetRequiredService<DriveNotifier>().Dispose();
            if (Services.GetService<EngineSupervisor>() is { } supervisor)
            {
                await supervisor.DisposeAsync().ConfigureAwait(true);
            }

            Services.GetService<RollingLog>()?.Dispose();
        }
        finally
        {
            // Whatever happened above, the window is gone from the screen: the process must follow.
            Exit();
        }
    }
}
