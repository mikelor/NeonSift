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
/// The one thing here that can ask anything of the internet is looking for a newer version,
/// and only with its switch on (<see cref="UpdateScreen"/> and <see cref="UpdateText"/>, tested).
/// </summary>
public sealed partial class AboutPage : UserControl
{
    private readonly Backend _backend;
    private readonly LicenseInventory _inventory = LicenseInventory.Current;
    private readonly Latest _asking = new();
    private LicenseRow? _open;
    private bool _android;
    private bool _build;
    private bool _showingSwitch;        // the switch is being set to what is kept, not pressed
    private Task<UpdateFinding?>? _looking;     // the asked-for look this screen is waiting on
    private ReleaseVersion? _offered;   // the version "Not this version" is about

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

        UpdatesHeading.Text = UpdateText.Title;
        UpdateSwitch.Header = UpdateText.Switch;
        UpdateSent.Text = UpdateText.WhatIsSent;
        UpdateSee.Content = UpdateText.OpenPage;
        UpdateNotThis.Content = UpdateText.NotThisVersion;
        Loaded += (_, _) =>
        {
            ShowUpdates();
            PickUpLook();
        };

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

    /// <summary>Settings came back from behind the photos, where the question may have been answered meanwhile.</summary>
    internal void Shown() => ShowUpdates();

    // The switch, "Look now" and when it last looked, by the choices as they are kept now.
    // Said aloud when the person did something that changed the line, not on coming to the screen.
    private void ShowUpdates(bool aloud = false)
    {
        var choices = _backend.Updates.Choices;
        _showingSwitch = true;
        UpdateSwitch.IsOn = choices.Enabled == true;
        _showingSwitch = false;

        var may = UpdateScreen.ShowsLookNow(choices);
        LookNow.Visibility = Seen(may);
        LookNow.Content = _looking is not null ? UpdateText.Looking : UpdateText.LookNow;
        var line = may ? UpdateText.LastLooked(choices, DateTimeOffset.UtcNow) : UpdateText.WhileOff;
        if (aloud && LastLooked.Text != line)
        {
            Live.Say(LastLooked, line);
        }
        else
        {
            LastLooked.Text = line;
        }

        if (!may)
        {
            UpdateResult.IsOpen = false;
        }
    }

    private void OnUpdateSwitch(object sender, RoutedEventArgs e)
    {
        if (_showingSwitch)
        {
            return;
        }

        Keep(() => _backend.Updates.SetEnabled(UpdateSwitch.IsOn), "The switch for looking for a newer version");
        ShowUpdates(aloud: true);
    }

    // Not turned off while it looks: a button that is turned off lets go of the keyboard.
    // A press while a look is under way joins that look.
    private void OnLookNow(object sender, RoutedEventArgs e) => _ = FollowAsync(_backend.LookNowAsync());

    /// <summary>
    /// A look asked for on an About screen that is gone, because the engine started again, or
    /// while this one was not on the screen: it is followed here, or said here if it has ended.
    /// </summary>
    private void PickUpLook()
    {
        if (_backend.LookOwed is { } look)
        {
            _ = FollowAsync(look);
        }
    }

    // The look is the backend's, which never lets it throw. Whichever screen is there when it
    // ends says what it found, once.
    private async Task FollowAsync(Task<UpdateFinding?> look)
    {
        if (ReferenceEquals(_looking, look))
        {
            return;     // already waiting on it
        }

        _looking = look;
        UpdateResult.IsOpen = false;
        ShowUpdates();
        var found = await look;
        if (!ReferenceEquals(_looking, look))
        {
            return;
        }

        _looking = null;
        if (found is null || !IsLoaded)
        {
            return;     // the window is closing, or this screen is not the one on show: the one that is picks it up
        }

        if (_backend.TakeAnswer(look))
        {
            Say(found);
        }

        ShowUpdates(aloud: true);
    }

    private void Say(UpdateFinding found)
    {
        // Turned off while it looked: the line beside the switch already says so.
        if (found is UpdateFinding.Off || UpdateText.For(found, LicenseInventory.Version, asked: true) is not { } notice)
        {
            return;
        }

        _offered = notice.Release?.Version;
        UpdateResult.Title = notice.Headline;
        UpdateResult.Message = notice.Detail;
        UpdateResult.Severity = found switch
        {
            UpdateFinding.Newest => InfoBarSeverity.Success,
            UpdateFinding.CouldNotLook => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Informational,
        };
        UpdateSee.NavigateUri = notice.Release?.Page;
        UpdateActions.Visibility = Seen(notice.Release is not null);
        UpdateResult.IsOpen = true;
    }

    private void OnUpdateNotThis(object sender, RoutedEventArgs e)
    {
        if (_offered is { } version)
        {
            Keep(() => _backend.Updates.Skip(version), "\"Not this version\"");
        }

        UpdateResult.IsOpen = false;
        LookNow.Focus(FocusState.Programmatic);     // the button that was pressed is gone
    }

    // The bar's own close button had the keyboard and is gone with it.
    private void OnUpdateResultClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
        {
            LookNow.Focus(FocusState.Programmatic);
        }
    }

    private void Keep(Action keep, string what)
    {
        try
        {
            keep();
            UpdateSaid.Text = "";
            UpdateSaid.Visibility = Visibility.Collapsed;
        }
        catch (IOException ex)
        {
            _backend.Report($"{what} could not be saved", ex);
            UpdateSaid.Visibility = Visibility.Visible;     // on the screen first, so that there is something to say aloud
            Live.Say(UpdateSaid, $"{UpdateText.NotKept} {Backend.SeeLog}");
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
