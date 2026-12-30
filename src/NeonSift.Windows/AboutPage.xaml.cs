using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Client;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>
/// About: what NeonSift is and what it is built from, with every license readable here.
/// Everything but two lines of state comes from inside the app: no request is made to show a
/// license, and the links open in the person's browser only when they choose one. What is
/// listed, and what the find box finds, is <see cref="AboutText"/>, which is tested.
/// </summary>
public sealed partial class AboutPage : UserControl
{
    private readonly Backend _backend;
    private readonly LicenseInventory _inventory = LicenseInventory.Current;
    private readonly Latest _asking = new();
    private LicenseRow? _open;
    private bool _android;
    private bool _build;

    internal AboutPage(Backend backend)
    {
        _backend = backend;
        InitializeComponent();
        Title.Text = AboutText.Title;
        Version.Text = AboutText.Version;
        Promise.Text = AboutText.Promise;
        Source.NavigateUri = AboutText.Repository;
        Guide.NavigateUri = AboutText.Guide;
        Report.NavigateUri = AboutText.Issues;
        Own.Text = AboutText.OwnLicense;
        OwnText.Text = LicenseInventory.OwnLicense;
        Artwork.Text = AboutText.Artwork;
        ArtworkLicense.NavigateUri = AboutText.ArtworkLicense;
        Apart.Text = AboutText.Apart;
        Model.Text = AboutText.Model;
        Npu.Text = AboutText.Npu;
        Built.Text = AboutText.Built;
        List();

        Loaded += (_, _) => _ = AskAsync();
        Unloaded += (_, _) => _asking.End();
    }

    /// <summary>
    /// Two lines of state on a screen that is complete without them: an engine that does not
    /// answer is the Engine part's to report, not this one's.
    /// </summary>
    private async Task AskAsync()
    {
        var turn = _asking.Begin(_backend.Closing);
        try
        {
            var model = await _backend.Client.GetModelSetupAsync(turn.Token);
            var npu = await _backend.Client.GetNpuSetupAsync(turn.Token);
            if (turn.IsLatest)
            {
                Model.Text = $"{AboutText.Model} {AboutText.ModelState(model)}";
                Npu.Text = $"{AboutText.Npu} {AboutText.NpuState(npu)}";
            }
        }
        catch (OperationCanceledException)
        {
            // The screen was left, or the window is closing.
        }
        catch (Exception ex) when (ex is NeonSiftApiException || Retries.IsPassing(ex))
        {
            _backend.Note("Where the model and the NPU stand could not be asked for the About screen", ex);
        }
        catch (Exception ex)
        {
            _backend.Report("Where the model and the NPU stand could not be shown on the About screen", ex);
        }
    }

    /// <summary>
    /// Shows what the find box finds. The Android app's packages and the build's are made only
    /// when asked for, by their button or by something typed: they are most of the lines.
    /// </summary>
    private void List()
    {
        var find = Find.Text;
        var finding = !string.IsNullOrWhiteSpace(find);
        _open = null;

        var windows = AboutText.InWindows(_inventory, find);
        Fill(InWindows, windows);

        var android = AboutText.InAndroidOnly(_inventory, find);
        var showAndroid = _android || finding;
        Fill(InAndroid, showAndroid ? android : []);
        InAndroid.Visibility = Seen(showAndroid);
        ShowAndroid.Visibility = Seen(!showAndroid);
        ShowAndroid.Content = $"Show all {android.Count}";

        var build = AboutText.BuildOnly(_inventory, find);
        var showBuild = _build || finding;
        BuildOnly.Text = showBuild ? string.Join('\n', build) : "";
        BuildOnly.Visibility = Seen(showBuild && build.Count > 0);
        ShowBuild.Visibility = Seen(!showBuild);
        ShowBuild.Content = $"Show all {build.Count}";

        var found = windows.Count + android.Count + build.Count;
        Found.Text = !finding ? "" : found == 0 ? "Nothing by that name." : found == 1 ? "1 found." : $"{found} found.";
        Found.Visibility = Seen(finding);
    }

    // The lines that stay are kept, so that one that is open stays open while its name still matches.
    private void Fill(StackPanel panel, IReadOnlyList<LicenseLine> lines)
    {
        var kept = panel.Children.OfType<LicenseRow>().ToDictionary(row => row.Line.Key);
        panel.Children.Clear();
        foreach (var line in lines)
        {
            if (!kept.TryGetValue(line.Key, out var row))
            {
                row = new LicenseRow(line, _inventory);
                row.Opened += OnOpened;
            }

            panel.Children.Add(row);
        }
    }

    // One license open at a time.
    private void OnOpened(LicenseRow row)
    {
        if (!ReferenceEquals(_open, row))
        {
            _open?.Close();
            _open = row;
        }
    }

    private void OnFind(object sender, TextChangedEventArgs e) => List();

    private void OnShowAndroid(object sender, RoutedEventArgs e)
    {
        _android = true;
        List();
        (InAndroid.Children.FirstOrDefault() as Control)?.Focus(FocusState.Programmatic);      // the button that was pressed is gone
    }

    private void OnShowBuild(object sender, RoutedEventArgs e)
    {
        _build = true;
        List();
        Find.Focus(FocusState.Programmatic);        // the button that was pressed is gone, and the list is text
    }

    private static Visibility Seen(bool seen) => seen ? Visibility.Visible : Visibility.Collapsed;
}
