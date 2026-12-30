using Microsoft.UI.Xaml.Controls;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>
/// Settings. Each part is made when it is first chosen and kept while the settings are, so
/// coming back to one finds it as it was left.
/// </summary>
public sealed partial class SettingsPage : UserControl
{
    private readonly Backend _backend;
    private FoldersPage? _folders;

    internal SettingsPage(Backend backend)
    {
        _backend = backend;
        InitializeComponent();
        Parts.SelectedItem = PartFolders;
    }

    private void OnPart(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(Parts.SelectedItem, PartFolders))
        {
            Part.Content = _folders ??= new FoldersPage(_backend);
        }
    }
}
