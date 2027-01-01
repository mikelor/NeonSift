using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Contracts;
using NeonSift.EngineHost;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace NeonSift.WindowsApp;

/// <summary>
/// The app's one window. Nothing of the library is shown until the engine has answered once.
/// After that the screens stay, under a strip while the engine is being started again. An
/// engine that has been given up on is the whole window, with the way to try again. What is
/// shown when is <see cref="EngineSession"/> and <see cref="EngineNotice"/>, which are tested.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly Backend _backend;
    private EngineSession _session = EngineSession.Fresh;
    private bool _closing;
    private object? _on;                                // what of the menu was on the screen until now
    private SearchQuery _search = SearchQuery.None;     // the one last seen in Photos or on the map: each takes it up from the other
    private SearchQuery? _before;                       // the one there was before the map was gone to for what is near a photo, which is no search of the person's
    private readonly OfferTurns _offers = new();        // so that a late answer never brings back an offer
    private UpdateFinding? _found;                      // what the app's own look for a newer version found
    private bool _offersKnown;                          // the engine has said whether the model or the NPU is to be offered

    // How long WinUI gets to end the process by itself once everything of ours is closed.
    private static readonly TimeSpan LongestExit = TimeSpan.FromSeconds(3);

    internal MainWindow(Backend backend)
    {
        _backend = backend;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Bar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;     // the height of ours
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Dark;     // as the app is, whatever Windows is set to

        SingleInstance.Own(WinRT.Interop.WindowNative.GetWindowHandle(this));
        WindowIcon.Apply(SingleInstance.OwnWindow);
        Place();

        Restarting.Message = EngineNotice.Restarting;
        AppWindow.Closing += OnClosing;

        // Raised on any thread. What the engine is doing is read when the window gets to it, so
        // news that waited in line never replaces newer news.
        _backend.Engine.Changed += _ => DispatcherQueue.TryEnqueue(Follow);
#if DEBUG
        DebugHooks.Start(this, () => InAlbums ? (Albums.Content as AlbumsPage)?.OpenAlbum : Screens.Content as LibraryPage);
#endif
        Follow();

        UpdateOffer.Title = UpdateText.Offer;
        UpdateOffer.Message = UpdateText.WhatIsSent;
        UpdateYes.Content = UpdateText.Yes;
        UpdateNo.Content = UpdateText.No;
        AutomationProperties.SetName(UpdateNo, UpdateText.NoAloud);
        UpdatePage.Content = UpdateText.OpenPage;
        UpdateSkip.Content = UpdateText.NotThisVersion;
        _ = LookForUpdateAsync();
    }

    /// <summary>
    /// The look the app makes by itself, once as it starts and once when the person says it may.
    /// With the switch off or the day not over it asks nobody. It does not wait for the engine
    /// and the engine knows nothing of it; what it finds is shown once there are screens.
    /// </summary>
    private async Task LookForUpdateAsync()
    {
        ShowUpdate();
        try
        {
            _found = await _backend.LookByItselfAsync();
        }
        catch (OperationCanceledException)
        {
            return;     // the window is closing
        }
        catch (Exception ex)
        {
            _backend.Report("Looking for a newer version failed", ex);
            return;
        }

        if (!_closing)
        {
            ShowUpdate();
        }
    }

    // By the choices as they are now: they may have been changed in Settings since the look.
    private void ShowUpdate()
    {
        var choices = _backend.Updates.Choices;
        UpdateOffer.IsOpen = UpdateScreen.Offers(choices, othersOffered: !_offersKnown || ModelOffer.IsOpen || NpuOffer.IsOpen);

        var notice = UpdateScreen.OverPhotos(_found, choices, LicenseInventory.Version);
        if (notice is { Release: { } release })
        {
            UpdateFound.Title = notice.Headline;
            UpdateFound.Message = notice.Detail;
            UpdatePage.NavigateUri = release.Page;
        }

        UpdateFound.IsOpen = notice is not null;
    }

    private void OnUpdateYes(object sender, RoutedEventArgs e)
    {
        if (AnswerUpdate(() => _backend.Updates.SetEnabled(true), "\"Yes, look\" for a newer version"))
        {
            _ = LookForUpdateAsync();
        }
    }

    private void OnUpdateNo(object sender, RoutedEventArgs e) =>
        AnswerUpdate(() => _backend.Updates.SetEnabled(false), "\"Not now\" for looking for a newer version");

    private void OnUpdateSkip(object sender, RoutedEventArgs e)
    {
        if (_found is UpdateFinding.Newer newer)
        {
            AnswerUpdate(() => _backend.Updates.Skip(newer.Release.Version), "\"Not this version\"");
        }

        _found = null;      // gone for as long as the window is open, whether or not it could be written down
        ShowUpdate();
    }

    // Closed with its own button: not said again until the app starts again and it is a day later.
    private void OnUpdateClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
        {
            _found = null;
            KeyboardToScreen();
        }
    }

    // The button that had the keyboard is gone with its bar: the screen under it takes it.
    private void KeyboardToScreen() => ((InAlbums ? Albums.Content : InMap ? Map.Content : Screens.Content) as Control)?.Focus(FocusState.Programmatic);

    /// <summary>
    /// Writes an answer down and takes its bar away. An answer that could not be kept is in the
    /// log, and the question is put again: on the way back from Settings, or at the next start.
    /// That is the harmless way to be wrong.
    /// </summary>
    private bool AnswerUpdate(Action keep, string what)
    {
        var kept = true;
        try
        {
            keep();
        }
        catch (IOException ex)
        {
            _backend.Report($"{what} was not remembered", ex);
            kept = false;
        }

        UpdateOffer.IsOpen = false;
        if (kept)
        {
            ShowUpdate();
        }

        KeyboardToScreen();
        return kept;
    }

    private void Place()
    {
        var room = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var dpi = PInvoke.GetDpiForWindow((HWND)SingleInstance.OwnWindow);
        var (width, height) = WindowSizes.Opening(dpi, room.Width, room.Height);
        AppWindow.MoveAndResize(new RectInt32(room.X + ((room.Width - width) / 2), room.Y + ((room.Height - height) / 2), width, height));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            (presenter.PreferredMinimumWidth, presenter.PreferredMinimumHeight) = WindowSizes.Smallest(dpi, room.Width, room.Height);
        }
    }

    private void Follow()
    {
        if (_closing)
        {
            return;
        }

        var before = _session;
        _session = before.On(_backend.Engine.State);

        if (_session.Generation != before.Generation)
        {
            Strip.Follow(_backend);
            // The search, the filters and the folder stay as they were: the engine that started
            // again has the same catalog.
            var library = new LibraryPage(_backend, (Screens.Content as LibraryPage)?.History);
            library.SettingsAsked += GoToSettings;
            library.NearAsked += ShowNear;
            Screens.Content = library;

            // Asks again too, and opens on the part that was open: an engine started again from
            // the Engine part comes back to it.
            if (InSettings)
            {
                var again = new SettingsPage(_backend, SettingsParts.OpensOn((Settings.Content as SettingsPage)?.Chosen));
                again.TakeKeyboard();
                Settings.Content = again;
            }
            else
            {
                Settings.Content = null;
            }

            // The albums ask again too. An album that was open is closed: the list is where the person is put.
            Albums.Content = InAlbums ? NewAlbums() : null;

            // The map too, with its search, and where it was. One that is not on the screen is made when it is next asked for.
            Map.Content = InMap ? NewMap(Map.Content as MapPage) : null;

            ModelOffer.IsOpen = NpuOffer.IsOpen = false;
            _offersKnown = false;
            _ = OfferAsync(_session.Generation);
            ShowUpdate();
        }

        var screens = _session.View is EngineView.Screens or EngineView.ScreensWhileRestarting;
        Strip.Visibility = Menu.Visibility = Show(screens);
        Screens.Visibility = Show(screens && InPhotos);
        Map.Visibility = Show(screens && InMap);
        Albums.Visibility = Show(screens && InAlbums);
        Settings.Visibility = Show(screens && InSettings);
        Offers.Visibility = Show(screens && !InSettings);
        Restarting.IsOpen = _session.View is EngineView.ScreensWhileRestarting;
        Gate.Visibility = Show(!screens);

        var notice = EngineNotice.For(_session);
        Mark.IsPulsing = !screens && notice.IsWaiting;
        Mark.Visibility = Show(notice.IsWaiting);
        Detail.Text = notice.Detail;
        Retry.Visibility = Show(notice.CanRetry);
        LogLine.Text = EngineNotice.LogLine(_backend.Engine.LogPath) ?? "";
        LogLine.Visibility = Show(notice.CanRetry && LogLine.Text.Length > 0);

        if (Heading.Text != notice.Heading)
        {
            Heading.Text = notice.Heading;
            if (!screens)
            {
                FrameworkElementAutomationPeer.FromElement(Heading)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        if (notice.CanRetry && before.View is not EngineView.GaveUp)
        {
            Retry.Focus(FocusState.Programmatic);       // the one thing there is to do
        }
    }

    private bool InSettings => ReferenceEquals(Menu.SelectedItem, MenuSettings);

    private bool InAlbums => ReferenceEquals(Menu.SelectedItem, MenuAlbums);

    private bool InMap => ReferenceEquals(Menu.SelectedItem, MenuMap);

    private bool InPhotos => !InSettings && !InAlbums && !InMap;

    private void OnSearchKey(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Menu.Visibility == Visibility.Collapsed)
        {
            return;     // no screen is shown
        }

        if (InMap)
        {
            (Map.Content as MapPage)?.FocusSearch();
        }
        else if (!InSettings)
        {
            (InAlbums ? (Albums.Content as AlbumsPage)?.OpenAlbum : Screens.Content as LibraryPage)?.FocusSearch();
        }

        args.Handled = true;
    }

    private MapPage NewMap(MapPage? before)
    {
        var map = new MapPage(_backend, before);
        map.SettingsAsked += GoToSettings;
        map.FolderAsked += () =>
        {
            Menu.SelectedItem = MenuPhotos;
            (Screens.Content as LibraryPage)?.FocusFolders();
        };
        return map;
    }

    private AlbumsPage NewAlbums()
    {
        var albums = new AlbumsPage(_backend);
        albums.SettingsAsked += GoToSettings;
        albums.NearAsked += ShowNear;
        return albums;
    }

    // Photos, Albums, Map or Settings. The library is hidden, not let go of: it is as it was left on the way back.
    private void OnMenu(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_closing || Screens.Content is null)
        {
            return;     // before the engine has answered there are no screens to choose between
        }

        Carry();
        if (InSettings)
        {
            if (Settings.Content is SettingsPage there)
            {
                there.Shown();
            }
            else
            {
                Settings.Content = new SettingsPage(_backend);
            }
        }
        else
        {
            (Settings.Content as SettingsPage)?.Hidden();
        }

        if (InAlbums)
        {
            if (Albums.Content is AlbumsPage albums)
            {
                albums.Shown();
            }
            else
            {
                Albums.Content = NewAlbums();
            }
        }

        Offers.Visibility = Show(!InSettings);
        Screens.Visibility = Show(InPhotos);
        Map.Visibility = Show(InMap);
        Albums.Visibility = Show(InAlbums);
        Settings.Visibility = Show(InSettings);

        // What was offered may have been answered in Settings meanwhile: an offer is asked
        // about again on the way back, and is not on the screen until the engine has said.
        if (!InSettings)
        {
            ModelOffer.IsOpen = NpuOffer.IsOpen = false;
            _offersKnown = false;
            _ = OfferAsync(_session.Generation);
            ShowUpdate();
        }
    }

    // Photos and the map are two looks at one search: whichever is gone to takes up what was searched for in the other.
    private void Carry()
    {
        var (library, map) = (Screens.Content as LibraryPage, Map.Content as MapPage);
        if (ReferenceEquals(_on, MenuMap) && map is not null)
        {
            // Nothing was searched for on the map since: Photos is as it was left, with the photo still open.
            _search = _before is { } before && map.History.Current.IsSameAs(SearchQuery.None) ? before : map.History.Current;
            _before = null;
            map.Hidden();
        }
        else if ((_on is null || ReferenceEquals(_on, MenuPhotos)) && library is not null)
        {
            _search = library.History.Current;
        }

        _on = Menu.SelectedItem;
        if (InMap)
        {
            if (map is null)
            {
                Map.Content = map = NewMap(null);
            }

            map.Take(_search);
            map.Shown();
        }
        else if (InPhotos)
        {
            library?.Take(_search);
        }
    }

    // From an open photo to the map around it. All photos are on it: what is near a photo is not only what was searched for.
    private void ShowNear(AssetInfo photo)
    {
        Menu.SelectedItem = MenuMap;
        _before = _search;
        (Map.Content as MapPage)?.ShowNear(photo);
    }

    /// <summary>
    /// Asks the engine whether the search model or the NPU is still unanswered, and brings up
    /// what is. An offer, not a report: with no answer there is nothing to offer, and
    /// Settings, Engine is where an engine that does not answer is said.
    /// </summary>
    private async Task OfferAsync(int generation)
    {
        var asking = _offers.Begin();
        var model = await AskAsync("the search model", async () => EngineText.ModelOffer(await _backend.Client.GetModelSetupAsync(_backend.Closing)));
        var npu = await AskAsync("the NPU", async () => EngineText.NpuOffer(await _backend.Client.GetNpuSetupAsync(_backend.Closing)));
        if (!_offers.MayShow(asking, generation, _session.Generation, InSettings, _closing))
        {
            return;     // another engine since, or asked again since, or the person went to Settings: asked anew then
        }

        Offer(ModelOffer, ModelAccept, model);
        Offer(NpuOffer, NpuAccept, npu);

        // The question about newer versions waits its turn behind these two.
        _offersKnown = true;
        ShowUpdate();
    }

    private async Task<SetupOffer?> AskAsync(string about, Func<Task<SetupOffer?>> ask)
    {
        try
        {
            return await ask();
        }
        catch (OperationCanceledException) when (_backend.Closing.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is NeonSift.Client.NeonSiftApiException || Retries.IsPassing(ex))
        {
            _backend.Note($"Whether to offer {about} could not be asked", ex);
            return null;
        }
        catch (Exception ex)
        {
            _backend.Report($"Whether to offer {about} could not be asked", ex);
            return null;
        }
    }

    private static void Offer(InfoBar bar, Button accept, SetupOffer? offer)
    {
        if (offer is not null)
        {
            bar.Title = offer.Heading;
            bar.Message = offer.Text;
            accept.Content = offer.Accept;
        }

        bar.IsOpen = offer is not null;
    }

    private void OnModelOffer(object sender, RoutedEventArgs e) => GoToSetup(npu: false);

    private void OnNpuOffer(object sender, RoutedEventArgs e) => GoToSetup(npu: true);

    // The offer stays for now: it is gone once the person has answered in Settings, where the next engine is asked.
    private void GoToSetup(bool npu)
    {
        Menu.SelectedItem = MenuSettings;
        (Settings.Content as SettingsPage)?.GoToSetup(npu);
    }

    // From a message over the photos: "Add a folder", "See what the engine needs".
    private void GoToSettings(SettingsPart part)
    {
        Menu.SelectedItem = MenuSettings;
        if (Settings.Content is SettingsPage settings)
        {
            settings.Go(part);
            settings.TakeKeyboard();
        }
    }

    private void OnModelNotNow(object sender, RoutedEventArgs e) =>
        _ = NotNowAsync(ModelOffer, "the search model", () => SetupOffers.NotNowAsync(
            () => _backend.Client.GetModelSetupAsync(_backend.Closing),
            setup => EngineText.ModelOffer(setup) is not null,
            () => _backend.Client.DeclineModelAsync(_backend.Closing)));

    private void OnNpuNotNow(object sender, RoutedEventArgs e) =>
        _ = NotNowAsync(NpuOffer, "the NPU", () => SetupOffers.NotNowAsync(
            () => _backend.Client.GetNpuSetupAsync(_backend.Closing),
            setup => EngineText.NpuOffer(setup) is not null,
            () => _backend.Client.WithdrawNpuLicenseAsync(_backend.Closing)));

    /// <summary>
    /// The engine remembers "not now", and is told only while the offer still stands: to the
    /// engine it is the same request as stopping a download. Should it not hear, the offer comes again next time,
    /// which is the harmless way to be wrong.
    /// </summary>
    private async Task NotNowAsync(InfoBar bar, string about, Func<Task> decline)
    {
        bar.IsOpen = false;
        ShowUpdate();       // its turn now, if this was the last of the two
        KeyboardToScreen();
        try
        {
            await decline();
        }
        catch (OperationCanceledException) when (_backend.Closing.IsCancellationRequested)
        {
            // The window is closing.
        }
        catch (Exception ex) when (ex is NeonSift.Client.NeonSiftApiException || Retries.IsPassing(ex))
        {
            _backend.Note($"\"Not now\" for {about} was not remembered", ex);
        }
        catch (Exception ex)
        {
            _backend.Report($"\"Not now\" for {about} was not remembered", ex);
        }
    }

    private static Visibility Show(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void OnRetry(object sender, RoutedEventArgs e) => _backend.Engine.Retry();

    /// <summary>
    /// Closing hides the window at once and then gives the engine the time it needs to finish
    /// its writes, before the process ends. Ending the process first would leave the engine to
    /// the job object, which ends it mid-write.
    /// </summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        if (_closing)
        {
            return;
        }

        _closing = true;
        try
        {
            sender.Hide();
            await _backend.CloseAsync();
        }
        finally
        {
            // Whatever happened above, the window is gone from the screen: the process must follow.
            // WinUI does not always end it: with a screen reader (or anything else that reads the
            // window for accessibility) attached and a photo opened, Exit returns and the process
            // stays, unseen, and would be the copy the next start hands over to. By now the engine
            // is stopped and the log is closed, so nothing is lost by ending it outright.
            new Thread(() =>
            {
                Thread.Sleep(LongestExit);
                PInvoke.TerminateProcess(PInvoke.GetCurrentProcess(), 0);
            })
            { IsBackground = true, Name = "Ends the app if closing stalls" }.Start();
            Application.Current.Exit();
        }
    }
}
