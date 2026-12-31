using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.Foundation;

namespace NeonSift.WindowsApp;

/// <summary>
/// The devices that may look through this library: whether anything outside this computer
/// can reach it at all, pairing one with a code that works once, and removing one in two
/// steps. Access is the app's own switch, written to its settings and read by the engine as
/// it starts, never a call to the engine. The words are <see cref="DevicesText"/> and
/// <see cref="PairingText"/>, which are tested. This screen asks anew each time it is shown, and is told when Settings is hidden
/// behind the photos, which does not unload it.
/// </summary>
public sealed partial class DevicesPage : UserControl
{
    private readonly Backend _backend;
    private readonly Latest _listing = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _clock;
    private LanStatus? _lan;
    private FirewallCheck? _firewall;       // null when access is off, the engine is another program's, or Windows would not say
    private bool _firewallUnread;           // the last of those: said, quietly
    private FirewallCommand? _fix;          // what lets the engine through, when there is something this app can do
    private bool _allowing;                 // Windows is asking, or the rule is being added
    private IReadOnlyList<DeviceInfo> _devices = Array.Empty<DeviceInfo>();
    private PairingCode? _code;
    private bool _busy;         // switching, asking for a code or removing: one thing at a time
    private bool _switching;    // the one of those that says so on its button, while the engine starts again
    private int _ticks;

    internal DevicesPage(Backend backend)
    {
        _backend = backend;
        InitializeComponent();
        About.Text = DevicesText.About;
        BeforeACode.Text = DevicesText.BeforeACode;
        Note.Text = "Loading…";

        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => _ = TickAsync();

        Loaded += (_, _) => _ = ListAsync();
        Unloaded += (_, _) =>
        {
            _listing.End();
            Hide();     // a code nobody is looking at is taken off the screen
        };
    }

    private TimeSpan Left => _code is { } code ? code.ExpiresUtc - DateTimeOffset.UtcNow : TimeSpan.Zero;

    private async Task ListAsync()
    {
        if (_backend.Closing.IsCancellationRequested)
        {
            return;
        }

        var turn = _listing.Begin(_backend.Closing);
        try
        {
            var lan = await _backend.Client.GetLanStatusAsync(turn.Token);
            var devices = await _backend.Client.GetDevicesAsync(turn.Token);
            var (firewall, unread) = await FirewallAsync(lan);
            if (turn.IsLatest)
            {
                (_lan, _devices) = (lan, devices);
                if (!_allowing)     // the button reads the firewall itself, and says what it read
                {
                    Read(lan, firewall, unread);
                    FirewallSaid.Text = "";     // what was said was about the firewall as it was
                }

                Show();
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again meanwhile, the screen was left, or the window is closing.
        }
        catch (Exception ex) when (ex is NeonSiftApiException || Retries.IsPassing(ex))
        {
            _backend.Note("The devices could not be listed", ex);
            if (turn.IsLatest)
            {
                Fail(ex is NeonSiftApiException refused ? refused.Error.Message : "The engine is not answering. It may be starting.");
            }
        }
        catch (Exception ex)
        {
            _backend.Report("The devices could not be shown", ex);
            if (turn.IsLatest)
            {
                Fail($"The devices could not be shown. {Backend.SeeLog}");
            }
        }
    }

    /// <summary>
    /// The engine's program, as the firewall's rules name it. A debug build can be told to
    /// look at another one, to see what this screen says about a program it did not start.
    /// </summary>
    private static string EngineProgram =>
#if DEBUG
        Environment.GetEnvironmentVariable("NEONSIFT_FIREWALL_PROGRAM") is { Length: > 0 } other ? other :
#endif
        AppPaths.EnginePath;

    /// <summary>
    /// Whether Windows Firewall lets a phone reach the engine. Asked only while access is on
    /// and this app started the engine, so the program is the one it knows. Not being able
    /// to tell is noted and nothing is said: a guess would be worse.
    /// </summary>
    private async Task<(FirewallCheck? Check, bool Unread)> FirewallAsync(LanStatus lan)
    {
        if (lan is not { Enabled: true, Port: { } port } || _backend.LanAccess is null)
        {
            return (null, false);
        }

        try
        {
            return (await Task.Run(() => WindowsFirewall.Look(EngineProgram, port)), false);
        }
        catch (Exception ex)
        {
            _backend.Note("Windows Firewall could not be read", ex);
            return (null, true);
        }
    }

    /// <summary>Keeps what was read of the firewall, and the command that would open what this app may open.</summary>
    private void Read(LanStatus lan, FirewallCheck? firewall, bool unread)
    {
        (_firewall, _firewallUnread) = (firewall, unread);
        _fix = firewall is not null && lan.Port is { } port ? Firewall.Fix(firewall, EngineProgram, port, Environment.SystemDirectory) : null;
    }

    // What was shown before stays under the note: it is likely still so.
    private void Fail(string why)
    {
        Note.Text = why;
        Note.Visibility = Again.Visibility = Visibility.Visible;
    }

    private void Show()
    {
        if (_lan is not { } lan)
        {
            return;
        }

        Note.Text = "";
        Note.Visibility = Again.Visibility = Visibility.Collapsed;
        Body.Visibility = Visibility.Visible;

        var access = DevicesText.Access(lan, _backend.LanAccess is not null, _switching);
        var hadKeyboard = TurnOn.FocusState != FocusState.Unfocused || TurnOff.FocusState != FocusState.Unfocused;
        State.Text = access.State;
        Offer(TurnOn, access.On ? null : access.Switch);
        Offer(TurnOff, access.On ? access.Switch : null);
        if (hadKeyboard)
        {
            (access.On ? TurnOff : TurnOn).Focus(FocusState.Programmatic);      // the switch is the other button now
        }

        SwitchNote.Text = access.Note;
        Put(Problem, access.Problem);
        Put(Reach, access.Reach);
        Fingerprint.Text = access.Fingerprint ?? "";
        AutomationProperties.SetName(Fingerprint, $"Certificate fingerprint {access.Fingerprint}");     // heard with what it is
        FingerprintPart.Visibility = Seen(access.Fingerprint is not null);

        var firewall = access.On && _firewall is { } check ? DevicesText.Firewall(check, _fix is not null) : null;
        var allowHadKeyboard = AllowFirewall.FocusState != FocusState.Unfocused;
        var unread = access.On && _firewallUnread;
        FirewallPart.Visibility = Seen(firewall is not null || unread);
        FirewallBar.Message = firewall?.Problem ?? "";
        FirewallBar.IsOpen = firewall?.Problem is not null;
        Offer(AllowFirewall, firewall?.Button is null ? null : _allowing ? DevicesText.Allowing : firewall.Button);
        FirewallNote.Text = firewall?.Note ?? (unread ? DevicesText.FirewallUnread : "");
        AutomationProperties.SetFullDescription(AllowFirewall, firewall?.Note ?? "");     // heard with the button: the permission asked, and what is left shut
        if (allowHadKeyboard && firewall?.Button is null)
        {
            TurnOff.Focus(FocusState.Programmatic);     // the button did its work and is gone
        }

        PairPart.Visibility = Seen(access.On);
        if (!access.On)
        {
            Hide();
        }

        var rows = List.Children.OfType<DeviceRow>().Where(row => row.Device is not null).ToDictionary(row => row.Device!.DeviceId);
        var now = DateTimeOffset.UtcNow;
        List.Children.Clear();
        foreach (var device in _devices)
        {
            if (!rows.TryGetValue(device.DeviceId, out var row))
            {
                row = new DeviceRow();
                row.RemoveAsked += asked => _ = RemoveAsync(row, asked);
            }

            row.Show(device, now);
            List.Children.Add(row);
        }

        None.Visibility = Seen(_devices.Count == 0);
    }

    private void Offer(Button button, string? label)
    {
        button.Visibility = Seen(label is not null);
        button.IsEnabled = !_busy;
        if (label is not null)
        {
            button.Content = label;
        }
    }

    private static void Put(TextBlock where, string? text)
    {
        where.Text = text ?? "";
        where.Visibility = Seen(text is { Length: > 0 });
    }

    private static Visibility Seen(bool seen) => seen ? Visibility.Visible : Visibility.Collapsed;

    private void OnAgain(object sender, RoutedEventArgs e) => _ = ListAsync();

    private async void OnSwitch(object sender, RoutedEventArgs e)
    {
        if (_busy || _lan is not { } lan)
        {
            return;
        }

        _busy = _switching = true;
        SwitchSaid.Text = "";
        Hide();
        Show();
        try
        {
            // The engine starts again and the window makes its settings anew for it, on this
            // part: when that happens this screen is not the one that shows the answer.
            if (_backend.SetLanAccess(!lan.Enabled) is { } why)
            {
                SwitchSaid.Text = why;
            }
            else
            {
                await ListAsync();
            }
        }
        catch (Exception ex)
        {
            // An event handler is the end of the line: what nothing expected is said here, not left to end the app.
            _backend.Report("Access from other devices could not be switched", ex);
            SwitchSaid.Text = $"That did not work. {Backend.SeeLog}";
        }
        finally
        {
            _busy = _switching = false;
            Show();
        }
    }

    private async void OnAllowFirewall(object sender, RoutedEventArgs e)
    {
        if (_busy || _fix is not { } shown || _lan is not { } lan || _firewall is not { } before)
        {
            return;
        }

        _busy = _allowing = true;
        FirewallSaid.Text = "";
        Show();
        try
        {
            // Read again first: the command is run with an administrator's permission, so it
            // is the one for the firewall as it is now, or none.
            var (fresh, unread) = await FirewallAsync(lan);
            Read(lan, fresh, unread);
            if (_fix != shown)
            {
                Live.Say(FirewallSaid, DevicesText.FirewallMoved);
                return;
            }

            var failed = false;
            try
            {
                if (!await WindowsFirewall.ChangeAsync(shown, _backend.Closing))
                {
                    Live.Say(FirewallSaid, DevicesText.NotAllowed);
                    return;
                }
            }
            catch (InvalidOperationException ex)
            {
                _backend.Report("Windows Firewall could not be changed", ex);
                failed = true;
            }

            // And again after: what is said is what was read, not what was hoped.
            var (now, nowUnread) = await FirewallAsync(lan);
            Read(lan, now, nowUnread);
            Live.Say(FirewallSaid, DevicesText.Allowed(now, failed, before.Fixable, Backend.SeeLog));
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            // An event handler is the end of the line: what nothing expected is said here, not left to end the app.
            _backend.Report("Windows Firewall could not be changed", ex);
            Live.Say(FirewallSaid, DevicesText.Allowed(null, failed: true, before.Fixable, Backend.SeeLog));
        }
        finally
        {
            _busy = _allowing = false;
            Show();
        }
    }

    /// <summary>
    /// Settings went behind the photos. It is hidden, not unloaded, so this is told: a code
    /// nobody is looking at is taken off the screen, and nothing is counted or asked meanwhile.
    /// </summary>
    internal void Hidden()
    {
        _listing.End();
        Hide();
    }

    /// <summary>Settings is on the screen again: a device may have been paired or removed elsewhere meanwhile.</summary>
    internal void Shown() => _ = ListAsync();

    private async void OnShowCode(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        ShowCode.IsEnabled = false;
        CodeSaid.Text = "";
        Paired.Visibility = Visibility.Collapsed;
        try
        {
            var code = await _backend.Client.CreatePairingCodeAsync(_backend.Closing);
            if (IsLoaded)
            {
                Reveal(code);
            }
        }
        catch (OperationCanceledException) when (_backend.Closing.IsCancellationRequested)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            CodeSaid.Text = Explain("A pairing code could not be made", ex);
        }
        finally
        {
            _busy = false;
            ShowCode.IsEnabled = true;
        }
    }

    private void Reveal(PairingCode code)
    {
        _code = code;
        _ticks = 0;
        Code.Text = PairingText.Spaced(code.Code);
        AutomationProperties.SetName(Code, $"Pairing code {PairingText.Spaced(code.Code)}");
        CodeLife.Text = DevicesText.CodeLife(Left);

        var link = _lan is { } lan ? PairingText.AppLink(lan, code.Code) : null;
        Square.Visibility = Seen(link is not null);
        CodeHelp.Text = DevicesText.CodeHelp(link is not null);
        if (link is not null)
        {
            var (runs, side) = PairingText.QrRuns(link);
            var squares = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var run in runs)
            {
                squares.Children.Add(new RectangleGeometry { Rect = new Rect(run.X, run.Y, run.Length, 1) });
            }

            Qr.Data = squares;
            (Qr.Width, Qr.Height) = (side, side);       // the quiet border is part of the square
        }

        Ask.Visibility = Visibility.Collapsed;
        CodePart.Visibility = Visibility.Visible;
        HideCode.Focus(FocusState.Programmatic);        // the button that was pressed is gone
        _clock.Start();
    }

    private void OnHideCode(object sender, RoutedEventArgs e)
    {
        Hide();
        ShowCode.Focus(FocusState.Programmatic);
    }

    private void Hide()
    {
        _clock.Stop();
        _code = null;
        Code.Text = "";
        Qr.Data = null;
        CodePart.Visibility = Visibility.Collapsed;
        Ask.Visibility = Visibility.Visible;
    }

    /// <summary>Once a second while a code shows: counts it down, and every other second looks for the device that used it.</summary>
    private async Task TickAsync()
    {
        var step = DevicesText.Step(_code is not null, Left, ++_ticks);
        if (step == CodeStep.TakeDown || _code is not { } code)
        {
            var had = HideCode.FocusState != FocusState.Unfocused;
            Hide();
            if (had)
            {
                ShowCode.Focus(FocusState.Programmatic);
            }

            return;
        }

        CodeLife.Text = DevicesText.CodeLife(Left);
        if (step != CodeStep.CountAndLook)
        {
            return;
        }

        try
        {
            var now = await _backend.Client.GetDevicesAsync(_backend.Closing);
            if (!ReferenceEquals(_code, code))
            {
                return;     // hidden, or another code asked for, meanwhile
            }

            var arrived = DevicesText.Arrived(_devices, now);
            _devices = now;
            if (arrived is not null)
            {
                // The code has been used; it is of no further use to anyone.
                Hide();
                Paired.Text = $"Paired: {arrived.Name}";
                Paired.Visibility = Visibility.Visible;
                ShowCode.Focus(FocusState.Programmatic);
            }

            Show();
        }
        catch (OperationCanceledException) when (_backend.Closing.IsCancellationRequested)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_code, code))
            {
                // The engine is starting again or gone, and the code died with it: said by taking it down.
                Hide();
                CodeSaid.Text = Explain("The devices could not be asked for while a code was shown", ex);
            }
        }
    }

    private async Task RemoveAsync(DeviceRow row, DeviceInfo device)
    {
        if (_busy)
        {
            row.Again();
            return;
        }

        _busy = true;
        Said.Text = "";
        try
        {
            await _backend.Client.RemoveDeviceAsync(device.DeviceId, _backend.Closing);
            await ListAsync();
            ShowCode.Focus(FocusState.Programmatic);        // the row that had the keyboard is gone
        }
        catch (OperationCanceledException) when (_backend.Closing.IsCancellationRequested)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            Said.Text = Explain("A device could not be removed", ex);
            row.Again();
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>What went wrong, for the screen, and in the log by how bad it is.</summary>
    private string Explain(string what, Exception ex)
    {
        if (ex is NeonSiftApiException refused)
        {
            return refused.Error.Message;       // the engine answered, and said why not
        }

        if (Retries.IsPassing(ex))
        {
            _backend.Note(what, ex);
            return "The engine is not answering. It may be starting; try again in a moment.";
        }

        _backend.Report(what, ex);
        return $"That did not work. {Backend.SeeLog}";
    }
}
