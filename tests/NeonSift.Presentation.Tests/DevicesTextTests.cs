using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class DevicesTextTests : IDisposable
{
    private const string Print = "AB:CD";
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public DevicesTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static readonly LanStatus s_off = new(false, null, [], null);
    private static readonly LanStatus s_on = new(true, 7443, ["192.168.4.20", "10.0.0.5"], Print);

    [Fact]
    public void Off_says_that_nothing_outside_can_reach_the_library_and_what_turning_it_on_does()
    {
        var access = DevicesText.Access(s_off, canSwitch: true, switching: false);

        Assert.False(access.On);
        Assert.Equal("Off. Nothing outside this computer can reach the library.", access.State);
        Assert.Equal("Turn on access from other devices", access.Switch);
        Assert.Contains("only for those", access.Note, StringComparison.Ordinal);
        Assert.Contains("private networks only", access.Note, StringComparison.Ordinal);
        Assert.Null(access.Reach);
        Assert.Null(access.Fingerprint);
    }

    [Fact]
    public void On_says_where_this_computer_answers_and_shows_the_fingerprint_to_compare()
    {
        var access = DevicesText.Access(s_on, canSwitch: true, switching: false);

        Assert.True(access.On);
        Assert.Equal("On, for devices that have been paired.", access.State);
        Assert.Equal("Turn off", access.Switch);
        Assert.Equal("This computer answers the NeonSift app on a paired phone at 192.168.4.20, 10.0.0.5, port 7443.", access.Reach);
        Assert.Equal(Print, access.Fingerprint);
        Assert.Null(access.Problem);
    }

    [Fact]
    public void On_with_no_network_address_is_a_problem_that_says_what_to_do()
    {
        var access = DevicesText.Access(s_on with { Addresses = [] }, canSwitch: true, switching: false);

        Assert.StartsWith("This computer has no network address", access.Problem, StringComparison.Ordinal);
        Assert.Null(access.Reach);
    }

    [Fact]
    public void While_the_engine_starts_again_the_switch_says_what_it_is_doing()
    {
        Assert.Equal("Turning on…", DevicesText.Access(s_off, canSwitch: true, switching: true).Switch);
        Assert.Equal("Turning off…", DevicesText.Access(s_on, canSwitch: true, switching: true).Switch);
    }

    [Fact]
    public void Where_another_program_started_the_engine_there_is_no_switch_and_it_is_said_who_decides()
    {
        var off = DevicesText.Access(s_off, canSwitch: false, switching: false);
        Assert.Null(off.Switch);
        Assert.Contains("the program that started NeonSift here", off.Note, StringComparison.Ordinal);
        Assert.Null(DevicesText.Access(s_on, canSwitch: false, switching: false).Switch);
    }

    [Fact]
    public void A_code_says_how_long_it_is_good_for_and_what_to_do_with_it()
    {
        Assert.Equal("Good for 4 min 05 s, for one device.", DevicesText.CodeLife(TimeSpan.FromSeconds(245)));
        Assert.Contains("point the phone's camera at the square", DevicesText.CodeHelp(withSquare: true), StringComparison.Ordinal);
        Assert.DoesNotContain("square", DevicesText.CodeHelp(withSquare: false), StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_is_taken_off_the_screen_the_moment_it_stops_working()
    {
        Assert.Equal(CodeStep.TakeDown, DevicesText.Step(shown: true, TimeSpan.Zero, second: 1));
        Assert.Equal(CodeStep.TakeDown, DevicesText.Step(shown: true, TimeSpan.FromSeconds(-3), second: 2));
        Assert.Equal(CodeStep.TakeDown, DevicesText.Step(shown: false, TimeSpan.FromMinutes(4), second: 1));     // hidden meanwhile
    }

    [Fact]
    public void While_a_code_is_good_it_is_counted_down_and_the_engine_is_asked_every_other_second_whether_it_was_used()
    {
        var left = TimeSpan.FromMinutes(4);
        Assert.Equal(
            [CodeStep.Count, CodeStep.CountAndLook, CodeStep.Count, CodeStep.CountAndLook],
            Enumerable.Range(1, 4).Select(second => DevicesText.Step(shown: true, left, second)));
        Assert.Equal(CodeStep.Count, DevicesText.Step(shown: true, TimeSpan.FromMilliseconds(1), second: 299));       // good to its last moment
    }

    [Fact]
    public void The_device_that_used_the_code_is_the_one_that_was_not_listed_before()
    {
        var when = DateTimeOffset.UnixEpoch;
        var old = new DeviceInfo(1, "Tablet", when, null);
        var phone = new DeviceInfo(2, "Phone", when, null);

        Assert.Equal(phone, DevicesText.Arrived([old], [old, phone]));
        Assert.Null(DevicesText.Arrived([old], [old]));
        Assert.Null(DevicesText.Arrived([old, phone], [phone]));      // one removed is not one arrived
    }

    [Fact]
    public void A_device_says_when_it_was_paired_and_last_used()
    {
        var paired = new DateTimeOffset(2026, 3, 9, 12, 0, 0, TimeSpan.Zero);
        var now = paired.AddDays(1);

        Assert.Equal($"Paired {paired.ToLocalTime():d MMM yyyy}, not used yet", DevicesText.Describe(new DeviceInfo(1, "Phone", paired, null), now));
        Assert.Equal($"Paired {paired.ToLocalTime():d MMM yyyy}, in use now", DevicesText.Describe(new DeviceInfo(1, "Phone", paired, now.AddSeconds(-30)), now));
    }

    [Fact]
    public void The_squares_of_a_QR_code_are_whole_stretches_inside_the_quiet_border()
    {
        const string Link = "neonsift://pair?host=192.168.4.20&port=7443&cert=AB#code=482913";
        var (runs, side) = PairingText.QrRuns(Link);
        var (_, pathSide) = PairingText.Qr(Link);

        Assert.Equal(pathSide, side);
        Assert.NotEmpty(runs);
        Assert.All(runs, run => Assert.True(run.X >= 3 && run.Y >= 3 && run.Length >= 1 && run.X + run.Length <= side - 3 && run.Y < side - 3));

        // Every QR code begins with the same corner mark: a bar seven squares long, then a ring.
        Assert.Contains(new QrRun(3, 3, 7), runs);
        Assert.Contains(new QrRun(3, 4, 1), runs);
        Assert.Contains(new QrRun(9, 4, 1), runs);
        Assert.Contains(new QrRun(5, 5, 3), runs);
        Assert.Contains(new QrRun(3, 9, 7), runs);

        // No two runs in a row touch or overlap: each is a whole stretch.
        foreach (var row in runs.GroupBy(run => run.Y))
        {
            var ordered = row.OrderBy(run => run.X).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                Assert.True(ordered[i].X > ordered[i - 1].X + ordered[i - 1].Length);
            }
        }
    }
}
