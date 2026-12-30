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
            Title = "NeonSift",
            Width = 1320,
            Height = 880,
            MinimumWidth = 640,
            MinimumHeight = 480,
        };
}
