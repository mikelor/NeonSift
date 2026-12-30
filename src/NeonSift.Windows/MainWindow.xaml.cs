using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NeonSift.EngineHost;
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
        DebugHooks.Start(this, () => Screens.Content as LibraryPage);
#endif
        Follow();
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
            Screens.Content = new LibraryPage(_backend);
            Settings.Content = InSettings ? new SettingsPage(_backend) : null;      // asks again too
        }

        var screens = _session.View is EngineView.Screens or EngineView.ScreensWhileRestarting;
        Strip.Visibility = Menu.Visibility = Show(screens);
        Screens.Visibility = Show(screens && !InSettings);
        Settings.Visibility = Show(screens && InSettings);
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

    // Photos or Settings. The library is hidden, not let go of: it is as it was left on the way back.
    private void OnMenu(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_closing || Screens.Content is null)
        {
            return;     // before the engine has answered there are no screens to choose between
        }

        if (InSettings)
        {
            Settings.Content ??= new SettingsPage(_backend);
        }

        Screens.Visibility = Show(!InSettings);
        Settings.Visibility = Show(InSettings);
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
