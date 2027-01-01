using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Presentation;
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
    private EnginePage? _engine;
    private DevicesPage? _devices;
    private AboutPage? _about;
    private bool _takesKeyboard;

    /// <param name="part">The part to open on: the one that was open, when the settings are made anew for an engine that started again.</param>
    internal SettingsPage(Backend backend, SettingsPart part = SettingsPart.Folders)
    {
        _backend = backend;
        InitializeComponent();
        Go(part);
    }

    /// <summary>The part that is open.</summary>
    internal SettingsPart Chosen =>
        ReferenceEquals(Parts.SelectedItem, PartEngine) ? SettingsPart.Engine
        : ReferenceEquals(Parts.SelectedItem, PartDevices) ? SettingsPart.Devices
        : ReferenceEquals(Parts.SelectedItem, PartAbout) ? SettingsPart.About
        : SettingsPart.Folders;

    internal void Go(SettingsPart part) => Parts.SelectedItem = part switch
    {
        SettingsPart.Engine => PartEngine,
        SettingsPart.Devices => PartDevices,
        SettingsPart.About => PartAbout,
        _ => PartFolders,
    };

    /// <summary>
    /// Puts the keyboard on the part that is open, for settings made anew while the person was
    /// in them: the button they pressed went with the settings before.
    /// </summary>
    internal void TakeKeyboard()
    {
        if (IsLoaded)
        {
            // Shown again a moment ago, perhaps: asked once it has been laid out.
            DispatcherQueue.TryEnqueue(() => (Parts.SelectedItem as Control)?.Focus(FocusState.Programmatic));
        }
        else if (!_takesKeyboard)
        {
            _takesKeyboard = true;      // asked twice before it is loaded, it still moves the keyboard once
            Loaded += OnLoadedTakeKeyboard;
        }
    }

    private void OnLoadedTakeKeyboard(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedTakeKeyboard;
        _takesKeyboard = false;
        (Parts.SelectedItem as Control)?.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Settings went behind the photos, or came back. It is hidden, not unloaded, so the part
    /// that is open is told: Devices takes its code down, and each asks again on the way back.
    /// </summary>
    internal void Hidden() => _devices?.Hidden();

    /// <inheritdoc cref="Hidden"/>
    internal void Shown()
    {
        switch (Part.Content)
        {
            case FoldersPage folders: folders.Shown(); break;
            case DevicesPage devices: devices.Shown(); break;
            case EnginePage engine: engine.Shown(); break;
            case AboutPage about: about.Shown(); break;
        }
    }

    /// <summary>Opens the Engine part at the search model or at the NPU, for the offers over the photos.</summary>
    internal void GoToSetup(bool npu)
    {
        Go(SettingsPart.Engine);
        _engine?.Bring(npu);
    }

    private void OnPart(object sender, SelectionChangedEventArgs e) => Part.Content = Chosen switch
    {
        SettingsPart.Engine => _engine ??= new EnginePage(_backend),
        SettingsPart.Devices => _devices ??= new DevicesPage(_backend),
        SettingsPart.About => _about ??= new AboutPage(_backend),
        _ => _folders ??= new FoldersPage(_backend),
    };
}
