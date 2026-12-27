namespace NeonSift.Maui;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new MainPage())
        {
            Title = AppWindowTitle,
            Width = 1320,
            Height = 880,
            MinimumWidth = 640,
            MinimumHeight = 480,
        };

    /// <summary>The window's title. A second copy of the app finds the first by it.</summary>
    public const string AppWindowTitle = "NeonSift";
}
