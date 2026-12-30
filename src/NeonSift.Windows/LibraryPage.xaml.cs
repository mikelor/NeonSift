using Microsoft.UI.Xaml.Controls;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

public sealed partial class LibraryPage : UserControl
{
    internal LibraryPage(Backend backend)
    {
        InitializeComponent();
        _ = DescribeAsync(backend);
    }

    private async Task DescribeAsync(Backend backend)
    {
        try
        {
            var system = await backend.Client.GetSystemInfoAsync(backend.Closing);
            Engine.Text = $"Engine {system.Version} on {system.Architecture}, {(system.Backend == "none" ? "with no search model in use" : $"making photos searchable on {system.Backend}")}.";
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
        catch (Exception ex)
        {
            backend.Report("The engine could not be asked about itself", ex);
            Engine.Text = "The engine did not say what it is running on.";
        }
    }
}
