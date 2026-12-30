using Microsoft.Extensions.DependencyInjection;
using Bunit;
using Microsoft.AspNetCore.Components;
using NeonSift.Contracts;
using NeonSift.UI.Layout;
using NeonSift.UI.Pages;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

/// <summary>The Devices screen: what is on, how to pair, who is paired (sprint 10).</summary>
public sealed class DevicesTests : UiTestContext
{
    private const string Fingerprint = "E2:DB:01:3F:8A:69:05:13:50:02:1B:72:F5:37:B7:D4:2C:9E:82:33:F7:F7:5F:EF:4D:70:64:36:0D:E8:5D:58";
    private static readonly DateTimeOffset s_now = new(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);

    private readonly HandClock _clock = new(s_now);

    private IRenderedComponent<Devices> RenderDevices(bool onEngineMachine = true, int? browserPort = 7321, IHostShell? shell = null)
    {
        Library.CodeExpires = s_now.AddMinutes(5);
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(onEngineMachine, shell, browserPort)));
        return Render<Devices>(parameters => parameters.Add(p => p.Time, _clock));
    }

    private void LanOn(params string[] addresses) => Library.Lan = new LanStatus(true, 7311, addresses.Length == 0 ? ["192.168.4.20"] : addresses, Fingerprint);

    [Fact]
    public void With_access_off_it_says_so_and_offers_no_code()
    {
        var page = RenderDevices(browserPort: null);

        page.WaitForAssertion(() => Assert.Contains("Off. Nothing outside this computer can reach the library.", page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("button"));
        Assert.Empty(page.FindAll(".ns-qr"));
        Assert.Contains("No devices are paired.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void With_access_on_it_gives_the_address_to_open_and_the_fingerprint_to_compare()
    {
        LanOn("192.168.4.20", "fd00::20");
        var page = RenderDevices();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".ns-addresses li").Count));
        Assert.Equal("https://192.168.4.20:7321/", page.FindAll(".ns-addresses code")[0].TextContent);
        Assert.Equal("https://[fd00::20]:7321/", page.FindAll(".ns-addresses code")[1].TextContent);
        Assert.Equal(Fingerprint, page.Find(".ns-fingerprint code").TextContent);

        // No code is made until it is asked for.
        Assert.Equal(0, Library.CodesMade);
        Assert.Empty(page.FindAll(".ns-code"));
    }

    [Fact]
    public void A_code_is_shown_large_with_a_qr_and_counts_down_until_it_is_gone()
    {
        LanOn();
        var page = RenderDevices();
        page.WaitForElement("button.ns-button-primary").Click();

        page.WaitForAssertion(() => Assert.Equal("482 913", page.Find(".ns-code").TextContent));
        Assert.Contains("Good for 5 min 00 s", page.Find(".ns-code-life").TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(page.Find(".ns-qr path").GetAttribute("d")!);
        Assert.Equal(1, Library.CodesMade);

        _clock.Advance(TimeSpan.FromSeconds(250));
        page.WaitForAssertion(() => Assert.Contains("Good for 50 seconds", page.Find(".ns-code-life").TextContent, StringComparison.Ordinal));

        _clock.Advance(TimeSpan.FromSeconds(51));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".ns-code")));
        Assert.Empty(page.FindAll(".ns-qr"));
        Assert.NotNull(page.Find("button.ns-button-primary"));
        Assert.False(_clock.IsTicking);
    }

    [Fact]
    public void When_a_device_uses_the_code_the_code_goes_and_the_device_is_named()
    {
        LanOn();
        var page = RenderDevices();
        page.WaitForElement("button.ns-button-primary").Click();
        page.WaitForElement(".ns-code");

        Library.Devices.Add(new DeviceInfo(3, "Kitchen tablet", s_now, null));
        _clock.Advance(TimeSpan.FromSeconds(2));

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".ns-code")));
        Assert.Contains("Paired:", page.Markup, StringComparison.Ordinal);
        var item = Assert.Single(page.FindAll(".ns-folders li"));
        Assert.Contains("Kitchen tablet", item.TextContent, StringComparison.Ordinal);
        Assert.Contains("not used yet", item.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_host_that_serves_no_browsers_shows_the_code_with_the_apps_qr_only()
    {
        LanOn();
        var page = RenderDevices(browserPort: null);
        page.WaitForElement("button.ns-button-primary").Click();

        page.WaitForAssertion(() => Assert.Equal("482 913", page.Find(".ns-code").TextContent));
        Assert.Contains("pairs the NeonSift app", page.Find(".ns-qr").GetAttribute("aria-label"), StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".ns-choice"));
        Assert.Empty(page.FindAll(".ns-addresses"));
        Assert.Contains("192.168.4.20, port 7311", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Where_both_can_be_paired_the_person_chooses_which_the_qr_is_for()
    {
        LanOn();
        var page = RenderDevices();
        page.WaitForElement("button.ns-button-primary").Click();
        page.WaitForElement(".ns-code");

        Assert.Contains("opens the pairing page", page.Find(".ns-qr").GetAttribute("aria-label"), StringComparison.Ordinal);
        var browsers = page.Find(".ns-qr path").GetAttribute("d");

        page.FindAll(".ns-choice button").Single(button => button.TextContent == "The NeonSift app").Click();

        Assert.Contains("pairs the NeonSift app", page.Find(".ns-qr").GetAttribute("aria-label"), StringComparison.Ordinal);
        Assert.NotEqual(browsers, page.Find(".ns-qr path").GetAttribute("d"));
        Assert.Equal("482 913", page.Find(".ns-code").TextContent);     // the same code either way
        Assert.Equal(1, Library.CodesMade);
    }

    [Fact]
    public void An_app_that_started_the_engine_has_the_switch_and_it_goes_through_the_app_not_the_engine()
    {
        var shell = new SwitchShell(Library) { On = false };
        var page = RenderDevices(browserPort: null, shell: shell);

        page.WaitForAssertion(() => Assert.Contains("Off. Nothing outside this computer", page.Markup, StringComparison.Ordinal));
        page.FindAll("button").Single(button => button.TextContent == "Turn on access from other devices").Click();

        page.WaitForAssertion(() => Assert.Contains("On, for devices that have been paired", page.Markup, StringComparison.Ordinal));
        Assert.Equal([true], shell.Asked);

        page.FindAll("button").Single(button => button.TextContent == "Turn off").Click();
        page.WaitForAssertion(() => Assert.Contains("Off. Nothing outside this computer", page.Markup, StringComparison.Ordinal));
        Assert.Equal([true, false], shell.Asked);
    }

    [Fact]
    public void A_switch_that_could_not_be_changed_says_why_and_changes_nothing()
    {
        var shell = new SwitchShell(Library) { On = false, Problem = "The setting could not be saved: disk full" };
        var page = RenderDevices(browserPort: null, shell: shell);

        page.WaitForElement("button.ns-button-primary").Click();

        page.WaitForAssertion(() => Assert.Contains("disk full", page.Markup, StringComparison.Ordinal));
        Assert.Contains("Off. Nothing outside this computer", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_host_with_no_switch_of_its_own_says_where_it_is_turned_on()
    {
        var page = RenderDevices(browserPort: null, shell: new SwitchShell(Library) { HasSwitch = false });

        page.WaitForAssertion(() => Assert.Contains("It is turned on when NeonSift starts", page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("button"));
    }

    [Fact]
    public void A_computer_with_no_network_address_says_so()
    {
        Library.Lan = new LanStatus(true, 7311, [], Fingerprint);
        var page = RenderDevices();

        page.WaitForAssertion(() => Assert.Contains("has no network address", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void Removing_a_device_takes_two_steps_and_can_be_called_off()
    {
        Library.Devices.Add(new DeviceInfo(1, "Phone", s_now.AddDays(-3), s_now.AddMinutes(-20)));
        Library.Devices.Add(new DeviceInfo(2, "Laptop", s_now.AddDays(-40), s_now.AddDays(-30)));
        var page = RenderDevices();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".ns-folders li").Count));
        Assert.Contains("last used 20 minutes ago", page.FindAll(".ns-folders li")[0].TextContent, StringComparison.Ordinal);

        page.FindAll(".ns-folders button")[0].Click();
        Assert.Contains("It loses access at once", page.Markup, StringComparison.Ordinal);
        page.FindAll(".ns-folders button").Single(button => button.TextContent == "Keep").Click();
        Assert.Equal(2, Library.Devices.Count);

        page.FindAll(".ns-folders button")[0].Click();
        page.Find(".ns-button-danger").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));
        Assert.Equal("Laptop", Assert.Single(Library.Devices).Name);
    }

    [Fact]
    public void A_paired_device_is_told_where_devices_are_looked_after_and_asks_the_engine_nothing()
    {
        LanOn();
        Library.Devices.Add(new DeviceInfo(1, "Phone", s_now, null));
        var page = RenderDevices(onEngineMachine: false);

        Assert.Contains("from the computer NeonSift runs on", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("button"));
        Assert.DoesNotContain("Phone", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Fingerprint, page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void The_way_to_this_screen_is_offered_only_at_the_engines_machine(bool onEngineMachine, bool offered)
    {
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(onEngineMachine)));
        Services.GetRequiredService<NavigationManager>().NavigateTo("engine#ns-model-heading");
        var layout = Render<MainLayout>();

        Assert.Equal(offered, layout.FindAll("nav a").Any(link => link.TextContent == "Devices"));
        Assert.Contains(layout.FindAll("nav a"), link => link.TextContent == "Folders");
        Assert.Contains(layout.FindAll("nav a"), link => link.TextContent == "About" && link.GetAttribute("href") == "about");
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("?q=settings", false)]
    [InlineData("folders", true)]
    [InlineData("devices", true)]
    [InlineData("engine", true)]
    [InlineData("about?x=1", true)]
    public void The_menu_is_photos_and_settings_and_settings_shows_its_screens_only_on_them(string address, bool inSettings)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(address);
        var layout = Render<MainLayout>();

        var menu = layout.FindAll("nav[aria-label=Sections] a");
        Assert.Equal([("Photos", ""), ("Settings", "folders")], menu.Select(link => (link.TextContent, link.GetAttribute("href")!)));
        Assert.Equal(inSettings, menu[1].ClassList.Contains("active"));
        Assert.Equal(inSettings ? "true" : null, menu[1].GetAttribute("aria-current"));
        Assert.Equal(inSettings ? 1 : 0, layout.FindAll("nav[aria-label=Settings]").Count);
    }

    [Fact]
    public void A_paired_device_sees_the_folders_but_nothing_that_changes_them()
    {
        Library.Roots.Add(LibraryClient.Root(1, "Trip", photos: 12));
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(false)));
        var page = Render<Folders>();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));
        Assert.Empty(page.FindAll("button"));
    }

    /// <summary>An app with the switch: turning it changes what the engine then says, as a restart does.</summary>
    private sealed class SwitchShell(LibraryClient library) : IHostShell
    {
        public bool HasSwitch { get; init; } = true;

        public bool On { get; set; }

        public string? Problem { get; init; }

        public List<bool> Asked { get; } = [];

        public bool? LanAccess => HasSwitch ? On : null;

        public Task<string?> SetLanAccessAsync(bool on, CancellationToken cancellationToken = default)
        {
            Asked.Add(on);
            if (Problem is null)
            {
                On = on;
                library.Lan = on ? new LanStatus(true, 7311, ["192.168.4.20"], Fingerprint) : new LanStatus(false, null, [], null);
            }

            return Task.FromResult(Problem);
        }

        public Task<string?> PickFolderAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task<string?> RevealAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    /// <summary>A clock moved by hand, a second at a time, that fires the screen's timer as it goes.</summary>
    private sealed class HandClock(DateTimeOffset now) : TimeProvider
    {
        private readonly Lock _gate = new();
        private Tick? _timer;

        public bool IsTicking
        {
            get
            {
                lock (_gate)
                {
                    return _timer is { Stopped: false };
                }
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
            {
                return now;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_gate)
            {
                return _timer = new Tick(callback);
            }
        }

        public void Advance(TimeSpan by)
        {
            for (var second = 0; second < by.TotalSeconds; second++)
            {
                Tick? timer;
                lock (_gate)
                {
                    now += TimeSpan.FromSeconds(1);
                    timer = _timer;
                }

                if (timer is { Stopped: false })
                {
                    timer.Callback(null);
                }
            }
        }

        private sealed class Tick(TimerCallback callback) : ITimer
        {
            public TimerCallback Callback { get; } = callback;

            public bool Stopped { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => Stopped = true;

            public ValueTask DisposeAsync()
            {
                Stopped = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}

public sealed class PairingTextTests
{
    [Theory]
    [InlineData("482913", "482 913")]
    [InlineData("12", "12")]
    public void A_code_is_set_in_two_groups(string code, string expected) => Assert.Equal(expected, PairingText.Spaced(code));

    [Theory]
    [InlineData(300, "5 min 00 s")]
    [InlineData(61, "1 min 01 s")]
    [InlineData(59.2, "60 seconds")]
    [InlineData(1, "1 second")]
    [InlineData(0, "")]
    [InlineData(-5, "")]
    public void Time_left_is_said_in_words(double seconds, string expected) => Assert.Equal(expected, PairingText.TimeLeft(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void The_link_in_the_qr_keeps_the_code_after_the_hash_where_no_server_is_sent_it()
    {
        var link = new Uri(PairingText.PairingLink("192.168.4.20", 7321, "482913"));

        Assert.Equal("https://192.168.4.20:7321/pair", link.GetLeftPart(UriPartial.Query));
        Assert.Equal("#482913", link.Fragment);
        Assert.Empty(link.Query);
    }

    [Fact]
    public void The_apps_qr_holds_where_the_engine_is_the_code_and_the_certificate_to_expect()
    {
        var lan = new LanStatus(true, 7311, ["192.168.4.20", "10.0.0.4"], "E2:DB:01:3F:8A:69:05:13:50:02:1B:72:F5:37:B7:D4:2C:9E:82:33:F7:F7:5F:EF:4D:70:64:36:0D:E8:5D:58");

        var read = PairingLink.TryParse(PairingText.AppLink(lan, "482913"));

        Assert.NotNull(read);
        Assert.Equal((7311, "482913", "E2DB013F8A69051350021B72F537B7D42C9E8233F7F75FEF4D7064360DE85D58"), (read.Port, read.Code, read.CertificateSha256));
        Assert.Equal(["192.168.4.20", "10.0.0.4"], read.Hosts);
    }

    [Theory]
    [InlineData(false, 7311, "192.168.4.20", "E2:DB")]      // no certificate worth the name
    [InlineData(true, 7311, null, null)]
    [InlineData(true, null, "192.168.4.20", null)]
    public void Without_an_address_a_port_and_a_certificate_there_is_no_qr_for_the_app(bool enabled, int? port, string? address, string? fingerprint) =>
        Assert.Null(PairingText.AppLink(new LanStatus(enabled, port, address is null ? [] : [address], fingerprint), "482913"));

    [Fact]
    public void A_qr_is_a_square_path_with_a_quiet_border()
    {
        var (path, side) = PairingText.Qr(PairingText.PairingLink("192.168.4.20", 7321, "482913"));

        Assert.StartsWith("M", path, StringComparison.Ordinal);
        Assert.InRange(side, 21 + 6, 60);
    }

    [Theory]
    [InlineData(null, "not used yet")]
    [InlineData(1, "in use now")]
    [InlineData(20, "last used 20 minutes ago")]
    [InlineData(90, "last used an hour ago")]
    [InlineData(300, "last used 5 hours ago")]
    public void When_a_device_was_last_used_is_said_plainly(int? minutesAgo, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, PairingText.LastSeen(minutesAgo is { } minutes ? now.AddMinutes(-minutes) : null, now));
    }
}
