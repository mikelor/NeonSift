using Microsoft.UI.Xaml.Controls;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>The parts of Settings.</summary>
internal enum SettingsPart
{
    Folders,
    Engine,
}

/// <summary>
/// Settings. Each part is made when it is first chosen and kept while the settings are, so
/// coming back to one finds it as it was left.
/// </summary>
public sealed partial class SettingsPage : UserControl
{
    private readonly Backend _backend;
    private FoldersPage? _folders;
    private EnginePage? _engine;

    /// <param name="part">The part to open on: the one that was open, when the settings are made anew for an engine that started again.</param>
    internal SettingsPage(Backend backend, SettingsPart part = SettingsPart.Folders)
    {
        _backend = backend;
        InitializeComponent();
        Go(part);
    }

    /// <summary>The part that is open.</summary>
    internal SettingsPart Chosen => ReferenceEquals(Parts.SelectedItem, PartEngine) ? SettingsPart.Engine : SettingsPart.Folders;

    internal void Go(SettingsPart part) => Parts.SelectedItem = part == SettingsPart.Engine ? PartEngine : PartFolders;

    /// <summary>Opens the Engine part at the search model or at the NPU, for the offers over the photos.</summary>
    internal void GoToSetup(bool npu)
    {
        Go(SettingsPart.Engine);
        _engine?.Bring(npu);
    }

    private void OnPart(object sender, SelectionChangedEventArgs e) => Part.Content = Chosen switch
    {
        SettingsPart.Engine => _engine ??= new EnginePage(_backend),
        _ => _folders ??= new FoldersPage(_backend),
    };
}
