using Microsoft.UI.Xaml;

namespace MapSpike.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "app.log"), $"{DateTime.Now:HH:mm:ss} {e.Exception}\n");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
