using Microsoft.UI.Xaml;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>One copy per data folder, the engine started with the window and stopped with it.</summary>
public partial class App : Application
{
    private MainWindow? _window;
    private Backend? _backend;

    public App()
    {
        if (!SingleInstance.TryClaim(AppPaths.DataDirectory))
        {
            SingleInstance.ShowTheOther(AppPaths.DataDirectory);
            Environment.Exit(0);
        }

        InitializeComponent();

        // Written down and not swallowed: the app still ends, and the log says of what.
        UnhandledException += (_, e) => _backend?.Report("The app stopped on an error", e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // The engine is on its way while the window is being made.
        _backend = Backend.Start();
        _window = new MainWindow(_backend);
        _window.Activate();
    }
}
