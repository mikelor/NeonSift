using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class FirewallTests
{
    private const string Engine = @"C:\Users\ana\AppData\Local\Programs\NeonSift\engine\NeonSift.Engine.exe";
    private const string System32 = @"C:\Windows\System32";
    private const int Port = 7311;

    // As Windows wrote them on a real computer, after "Public networks" alone was ticked when it asked.
    private const string AllowedOnPublic =
        @"v2.10|Action=Allow|Active=TRUE|Dir=In|Protocol=6|Profile=Public|App=c:\users\ana\appdata\local\programs\neonsift\engine\neonsift.engine.exe|Name=NeonSift.Engine|Desc=NeonSift.Engine|Defer=User|";

    private const string BlockedOnPrivate =
        @"v2.10|Action=Block|Active=TRUE|Dir=In|Protocol=6|Profile=Private|App=c:\users\ana\appdata\local\programs\neonsift\engine\neonsift.engine.exe|Name=NeonSift.Engine|";

    private static readonly FirewallNet s_private = new(FirewallNets.Private, On: true);
    private static readonly FirewallNet s_public = new(FirewallNets.Public, On: true);

    private static FirewallCheck Look(IEnumerable<FirewallNet> current, params string[] rules) =>
        Firewall.Look(current, rules.Select(rule => FirewallRule.Parse(rule)).OfType<FirewallRule>(), Engine, Port);

    [Fact]
    public void A_rule_is_read_as_Windows_keeps_it()
    {
        var rule = FirewallRule.Parse(AllowedOnPublic);

        Assert.NotNull(rule);
        Assert.True(rule.Allows);
        Assert.Equal(FirewallNets.Public, rule.Nets);
        Assert.True(rule.Names(Engine));        // Windows keeps the path in small letters
        Assert.Empty(rule.Ports);
        Assert.True(rule.Covers(Engine, Port));
        Assert.False(rule.Covers(@"C:\Other\NeonSift.Engine.exe", Port));
    }

    [Fact]
    public void A_rule_that_names_no_network_holds_on_all_of_them()
    {
        var rule = FirewallRule.Parse(@"v2.30|Action=Allow|Active=TRUE|Dir=In|Protocol=6|LPort=7311|Name=Mine|");

        Assert.NotNull(rule);
        Assert.Equal(FirewallNets.All, rule.Nets);
        Assert.Null(rule.Program);
        Assert.True(rule.Covers(Engine, 7311));
        Assert.False(rule.Covers(Engine, 7312));
    }

    [Fact]
    public void Several_networks_and_a_range_of_ports_are_read()
    {
        var rule = FirewallRule.Parse(@"v2.30|Action=Allow|Active=TRUE|Dir=In|Protocol=6|Profile=Domain|Profile=Private|LPort=80|LPort2_10=7000-7400|Name=Mine|");

        Assert.NotNull(rule);
        Assert.Equal(FirewallNets.Domain | FirewallNets.Private, rule.Nets);
        Assert.True(rule.Covers(Engine, 7311));
        Assert.True(rule.Covers(Engine, 80));
        Assert.False(rule.Covers(Engine, 81));
    }

    [Theory]
    [InlineData(@"v2.10|Action=Allow|Active=FALSE|Dir=In|Protocol=6|App=x.exe|")]                    // switched off
    [InlineData(@"v2.10|Action=Allow|Active=TRUE|Dir=Out|Protocol=6|App=x.exe|")]                    // outgoing
    [InlineData(@"v2.10|Action=Allow|Active=TRUE|Dir=In|Protocol=17|App=x.exe|")]                    // UDP
    [InlineData(@"v2.10|Action=Allow|Active=TRUE|Dir=In|Protocol=6|App=svchost.exe|Svc=termservice|")]   // a Windows service
    [InlineData(@"v2.10|Action=Allow|Active=TRUE|Dir=In|Protocol=6|AppPkgId=S-1-15-2-1|")]           // a Store app
    [InlineData(@"v2.10|Action=Allow|Active=TRUE|Dir=In|Protocol=6|LPort=RPC|")]                     // a port by a name of Windows' own
    [InlineData(@"v2.10|Active=TRUE|Dir=In|Protocol=6|App=x.exe|")]                                  // neither allows nor blocks
    [InlineData("")]
    public void A_rule_that_says_nothing_about_a_program_answering_on_TCP_is_left_out(string text) =>
        Assert.Null(FirewallRule.Parse(text));

    [Fact]
    public void A_rule_for_any_protocol_counts()
    {
        var rule = FirewallRule.Parse(@"v2.10|Action=Block|Active=TRUE|Dir=In|App=" + Engine + "|");

        Assert.NotNull(rule);
        Assert.False(rule.Allows);
    }

    [Fact]
    public void With_no_rule_for_it_the_program_is_stopped_and_that_can_be_fixed()
    {
        var check = Look([s_private]);

        Assert.True(check.Blocked);
        Assert.Equal(FirewallNets.Private, check.Shut);
        Assert.Equal(FirewallNets.None, check.ShutByRule);
        Assert.True(check.Fixable);
    }

    [Fact]
    public void Allowed_on_public_only_it_is_stopped_on_the_private_network_the_phone_is_on()
    {
        var check = Look([s_private, s_public], AllowedOnPublic);

        Assert.Equal(FirewallNets.Public, check.Open);
        Assert.Equal(FirewallNets.Private, check.Shut);
        Assert.Equal(FirewallNets.Public, check.Allowed);
        Assert.True(check.Fixable);
    }

    [Fact]
    public void Only_the_networks_this_computer_is_on_now_are_judged()
    {
        var check = Look([s_public], AllowedOnPublic);

        Assert.False(check.Blocked);
        Assert.False(check.Fixable);
        Assert.Equal(FirewallNets.Public, check.Open);
    }

    [Fact]
    public void A_rule_that_blocks_beats_one_that_allows()
    {
        var check = Look([s_private], BlockedOnPrivate, AllowedOnPublic.Replace("Profile=Public", "Profile=Private", StringComparison.Ordinal));

        Assert.Equal(FirewallNets.Private, check.Shut);
        Assert.Equal(FirewallNets.Private, check.ShutByRule);
        Assert.True(check.Fixable);
        Assert.Equal(FirewallNets.None, check.Allowed);     // the block takes the allowance away
    }

    [Fact]
    public void A_firewall_that_is_off_lets_everything_in()
    {
        var check = Look([new(FirewallNets.Private, On: false)], BlockedOnPrivate);

        Assert.False(check.Blocked);
        Assert.Equal(FirewallNets.Private, check.Open);
    }

    [Fact]
    public void A_firewall_told_to_let_in_what_no_rule_speaks_of_does()
    {
        Assert.False(Look([new(FirewallNets.Private, On: true, LetsInUnlessBlocked: true)]).Blocked);
        Assert.True(Look([new(FirewallNets.Private, On: true, LetsInUnlessBlocked: true)], BlockedOnPrivate).Blocked);
    }

    [Fact]
    public void Blocking_all_incoming_connections_is_not_something_a_rule_can_fix()
    {
        var check = Look([new(FirewallNets.Public, On: true, BlocksAll: true)], AllowedOnPublic);

        Assert.Equal(FirewallNets.Public, check.Shut);
        Assert.False(check.Fixable);
        Assert.Null(Firewall.Fix(check, Engine, System32));
    }

    [Fact]
    public void A_block_set_by_policy_or_about_every_program_is_not_ours_to_take_away()
    {
        var policy = Firewall.Look([s_private], [FirewallRule.Parse(BlockedOnPrivate, fromPolicy: true)!], Engine, Port);
        var everyone = Look([s_private], @"v2.10|Action=Block|Active=TRUE|Dir=In|Protocol=6|LPort=7311|Name=Shut|");

        Assert.False(policy.Fixable);
        Assert.False(everyone.Fixable);
        Assert.Equal(FirewallNets.Private, everyone.ShutByRule);
    }

    [Fact]
    public void The_fix_adds_one_rule_for_the_program_on_TCP_where_it_is_stopped()
    {
        var fix = Firewall.Fix(Look([s_private, s_public], AllowedOnPublic), Engine, System32);

        Assert.NotNull(fix);
        Assert.Equal(@"C:\Windows\System32\netsh.exe", fix.File);
        Assert.Equal(
            $"advfirewall firewall add rule name=\"NeonSift (access from other devices)\" dir=in action=allow program=\"{Engine}\" protocol=TCP profile=private",
            fix.Arguments);
    }

    [Fact]
    public void Stopped_on_two_kinds_of_network_the_fix_names_both()
    {
        var fix = Firewall.Fix(Look([s_private, s_public]), Engine, System32);

        Assert.EndsWith("profile=private,public", fix!.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Where_a_rule_blocks_it_the_programs_rules_are_replaced_and_what_was_allowed_is_kept()
    {
        var fix = Firewall.Fix(Look([s_private], BlockedOnPrivate, AllowedOnPublic), Engine, System32);

        Assert.NotNull(fix);
        Assert.Equal(@"C:\Windows\System32\cmd.exe", fix.File);
        Assert.Equal(
            "/d /s /c \"\"C:\\Windows\\System32\\netsh.exe\" advfirewall firewall delete rule name=all dir=in program=\"" + Engine + "\" & " +
            "\"C:\\Windows\\System32\\netsh.exe\" advfirewall firewall add rule name=\"NeonSift (access from other devices)\" dir=in action=allow program=\"" + Engine +
            "\" protocol=TCP profile=private,public\"",
            fix.Arguments);
    }

    [Fact]
    public void A_path_the_command_could_read_wrongly_is_never_given_to_it()
    {
        var blocked = Firewall.Look([s_private], [new(false, FirewallNets.Private, @"C:\100%\e.exe", [])], @"C:\100%\e.exe", Port);
        var none = Firewall.Look([s_private], [], "C:\\a\" & calc & \"\\e.exe", Port);

        Assert.True(blocked.Fixable);
        Assert.Null(Firewall.Fix(blocked, @"C:\100%\e.exe", System32));        // the command prompt would read %…%
        Assert.Null(Firewall.Fix(none, "C:\\a\" & calc & \"\\e.exe", System32));
        Assert.NotNull(Firewall.Fix(Firewall.Look([s_private], [], @"C:\100%\e.exe", Port), @"C:\100%\e.exe", System32));   // no command prompt, no harm
    }

    [Fact]
    public void The_screen_says_which_network_is_shut_and_what_the_button_does()
    {
        var view = DevicesText.Firewall(Look([s_private]), canFix: true);

        Assert.Contains("on a Private network now", view.Problem, StringComparison.Ordinal);
        Assert.Equal("Allow through Windows Firewall", view.Button);
        Assert.Contains("administrator's permission", view.Note, StringComparison.Ordinal);
        Assert.DoesNotContain("café", view.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_on_one_network_and_shut_on_another_is_said_as_that()
    {
        var view = DevicesText.Firewall(Look([s_private, s_public], AllowedOnPublic), canFix: true);

        Assert.Contains("on a Public network but not on a Private network", view.Problem, StringComparison.Ordinal);
        Assert.Contains("A phone on a Private network gets no answer.", view.Problem, StringComparison.Ordinal);
        Assert.Contains("answer paired devices on a Private network.", view.Note, StringComparison.Ordinal);
        Assert.NotNull(view.Button);
    }

    [Fact]
    public void Opening_a_public_network_comes_with_a_warning()
    {
        var view = DevicesText.Firewall(Look([s_private, s_public]), canFix: true);

        Assert.Contains("on Private and Public networks now", view.Problem, StringComparison.Ordinal);
        Assert.Contains("only if this network is your own", view.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_app_cannot_change_gets_no_button_and_says_where_it_is_changed()
    {
        var all = DevicesText.Firewall(Look([new(FirewallNets.Private, On: true, BlocksAll: true)]), canFix: false);
        var rule = DevicesText.Firewall(Look([s_private], @"v2.10|Action=Block|Active=TRUE|Dir=In|Protocol=6|LPort=7311|"), canFix: false);
        var path = DevicesText.Firewall(Look([s_private]), canFix: false);

        Assert.Null(all.Button);
        Assert.Contains("block all incoming connections", all.Note, StringComparison.Ordinal);
        Assert.Null(rule.Button);
        Assert.Contains("cannot change that rule", rule.Note, StringComparison.Ordinal);
        Assert.Null(path.Button);
        Assert.Contains("Windows Security", path.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_firewall_that_is_not_in_the_way_says_what_else_to_look_at()
    {
        var view = DevicesText.Firewall(Look([s_public], AllowedOnPublic), canFix: false);

        Assert.Null(view.Problem);
        Assert.Null(view.Button);
        Assert.Contains("VPN", view.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void After_the_change_the_screen_says_what_is_so_now()
    {
        Assert.Equal("Windows Firewall now lets paired devices reach NeonSift.", DevicesText.Allowed(Look([s_public], AllowedOnPublic)));
        Assert.Contains("still stops other devices on a Private network", DevicesText.Allowed(Look([s_private])), StringComparison.Ordinal);
    }
}
