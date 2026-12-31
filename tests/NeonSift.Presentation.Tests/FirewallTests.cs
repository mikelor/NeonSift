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

    private const string Log = "See the log.";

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
        Assert.Equal("NeonSift.Engine", rule.Name);
        Assert.False(rule.Narrowed);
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
    public void An_allowance_for_the_local_network_counts_and_one_for_some_addresses_does_not()
    {
        var local = AllowedOnPublic.Replace("Profile=Public", "Profile=Private|RA4=LocalSubnet|RA6=LocalSubnet", StringComparison.Ordinal);
        var some = AllowedOnPublic.Replace("Profile=Public", "Profile=Private|RA4=10.0.0.7", StringComparison.Ordinal);

        Assert.False(FirewallRule.Parse(local)!.Narrowed);
        Assert.True(FirewallRule.Parse(some)!.Narrowed);
        Assert.False(Look([s_private], local).Blocked);
        Assert.Equal(FirewallNets.Private, Look([s_private], some).Fixable);     // the phone may not be one of them
    }

    [Fact]
    public void With_no_rule_for_it_the_program_is_stopped_and_that_can_be_fixed()
    {
        var check = Look([s_private]);

        Assert.True(check.Blocked);
        Assert.Equal(FirewallNets.Private, check.Shut);
        Assert.Equal(FirewallNets.None, check.ShutByRule);
        Assert.Equal(FirewallNets.Private, check.Fixable);
    }

    [Fact]
    public void Allowed_on_public_only_it_is_stopped_on_the_private_network_the_phone_is_on()
    {
        var check = Look([s_private, s_public], AllowedOnPublic);

        Assert.Equal(FirewallNets.Public, check.Open);
        Assert.Equal(FirewallNets.Private, check.Shut);
        Assert.Equal(FirewallNets.Private, check.Fixable);
    }

    [Fact]
    public void Only_the_networks_this_computer_is_on_now_are_judged()
    {
        var check = Look([s_public], AllowedOnPublic);

        Assert.False(check.Blocked);
        Assert.Equal(FirewallNets.None, check.Fixable);
        Assert.Equal(FirewallNets.Public, check.Open);
    }

    [Fact]
    public void A_public_network_is_never_one_this_app_opens()
    {
        var both = Look([s_private, s_public]);
        var alone = Look([s_public]);

        Assert.Equal(FirewallNets.Private | FirewallNets.Public, both.Shut);
        Assert.Equal(FirewallNets.Private, both.Fixable);
        Assert.Equal(FirewallNets.None, alone.Fixable);
        Assert.Null(Firewall.Fix(alone, Engine, Port, System32));
    }

    [Fact]
    public void A_rule_that_blocks_beats_one_that_allows_and_is_named_not_removed()
    {
        var check = Look([s_private], BlockedOnPrivate, AllowedOnPublic.Replace("Profile=Public", "Profile=Private", StringComparison.Ordinal));

        Assert.Equal(FirewallNets.Private, check.Shut);
        Assert.Equal(FirewallNets.Private, check.ShutByRule);
        Assert.Equal(["NeonSift.Engine"], check.Blocking);
        Assert.Equal(FirewallNets.None, check.Fixable);
        Assert.Null(Firewall.Fix(check, Engine, Port, System32));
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
        var check = Look([new(FirewallNets.Private, On: true, BlocksAll: true)], AllowedOnPublic.Replace("Profile=Public", "Profile=Private", StringComparison.Ordinal));

        Assert.Equal(FirewallNets.Private, check.Shut);
        Assert.Equal(FirewallNets.Private, check.BlocksAll);
        Assert.Equal(FirewallNets.None, check.Fixable);
    }

    [Fact]
    public void Where_policy_has_Windows_ignore_local_rules_they_are_not_counted_and_none_is_offered()
    {
        var local = FirewallRule.Parse(AllowedOnPublic.Replace("Profile=Public", "Profile=Private", StringComparison.Ordinal))!;
        var policy = local with { FromPolicy = true };

        var ignored = Firewall.Look([s_private], [local], Engine, Port, localRulesIgnored: true);
        var allowedByPolicy = Firewall.Look([s_private], [policy], Engine, Port, localRulesIgnored: true);

        Assert.True(ignored.Blocked);       // the rule is there, and Windows does not use it
        Assert.True(ignored.LocalRulesIgnored);
        Assert.Equal(FirewallNets.None, ignored.Fixable);
        Assert.Null(Firewall.Fix(ignored, Engine, Port, System32));
        Assert.False(allowedByPolicy.Blocked);
    }

    [Fact]
    public void The_fix_adds_one_rule_for_the_program_its_port_and_the_local_network_where_it_is_stopped()
    {
        var fix = Firewall.Fix(Look([s_private, s_public], AllowedOnPublic), Engine, Port, System32);

        Assert.NotNull(fix);
        Assert.Equal(@"C:\Windows\System32\netsh.exe", fix.File);
        Assert.Equal(
            $"advfirewall firewall add rule name=\"NeonSift (access from other devices)\" dir=in action=allow program=\"{Engine}\" protocol=TCP localport=7311 remoteip=LocalSubnet profile=private",
            fix.Arguments);
        Assert.DoesNotContain("delete", fix.Arguments, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_rule_the_fix_adds_is_read_back_as_letting_the_program_through()
    {
        // As Windows keeps the rule that command makes.
        var added = $"v2.33|Action=Allow|Active=TRUE|Dir=In|Protocol=6|Profile=Private|LPort=7311|RA4=LocalSubnet|RA6=LocalSubnet|App={Engine}|Name={Firewall.RuleName}|";

        Assert.False(Look([s_private], added).Blocked);
    }

    [Fact]
    public void Stopped_on_domain_and_private_networks_the_fix_names_both()
    {
        var fix = Firewall.Fix(Look([new(FirewallNets.Domain, On: true), s_private, s_public]), Engine, Port, System32);

        Assert.EndsWith("profile=domain,private", fix!.Arguments, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("C:\\a\" & calc & \"\\e.exe")]
    [InlineData("C:\\a\ne.exe")]
    public void A_path_the_command_could_read_wrongly_is_never_given_to_it(string program)
    {
        var check = Firewall.Look([s_private], [], program, Port);

        Assert.Equal(FirewallNets.Private, check.Fixable);
        Assert.Null(Firewall.Fix(check, program, Port, System32));
    }

    [Fact]
    public void The_screen_says_which_network_is_shut_and_what_the_button_does()
    {
        var view = DevicesText.Firewall(Look([s_private]), canFix: true);

        Assert.Contains("on a Private network now", view.Problem, StringComparison.Ordinal);
        Assert.Equal("Allow through Windows Firewall", view.Button);
        Assert.Contains("administrator's permission", view.Note, StringComparison.Ordinal);
        Assert.Contains("devices on the same local network, on a Private network.", view.Note, StringComparison.Ordinal);
        Assert.Contains("no rule is removed", view.Note, StringComparison.Ordinal);
        Assert.DoesNotContain("café", view.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_on_one_network_and_shut_on_another_is_said_as_that()
    {
        var view = DevicesText.Firewall(Look([s_private, s_public], AllowedOnPublic), canFix: true);

        Assert.Contains("on a Public network but not on a Private network", view.Problem, StringComparison.Ordinal);
        Assert.Contains("A phone on a Private network gets no answer.", view.Problem, StringComparison.Ordinal);
        Assert.NotNull(view.Button);
    }

    [Fact]
    public void The_button_opens_the_private_network_and_says_it_leaves_the_public_one()
    {
        var view = DevicesText.Firewall(Look([s_private, s_public]), canFix: true);

        Assert.Contains("on Private and Public networks now", view.Problem, StringComparison.Ordinal);
        Assert.NotNull(view.Button);
        Assert.Contains("on a Private network.", view.Note, StringComparison.Ordinal);
        Assert.Contains("It leaves a Public network as it is.", view.Note, StringComparison.Ordinal);
        Assert.Contains("set it to Private", view.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void On_a_public_network_alone_there_is_no_button_and_the_way_to_make_it_private_is_said()
    {
        var view = DevicesText.Firewall(Look([s_public]), canFix: false);

        Assert.Null(view.Button);
        Assert.Contains("NeonSift does not open those", view.Note, StringComparison.Ordinal);
        Assert.Contains("set it to Private", view.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_app_cannot_change_gets_no_button_and_says_where_it_is_changed()
    {
        var all = DevicesText.Firewall(Look([new(FirewallNets.Private, On: true, BlocksAll: true)]), canFix: false);
        var rule = DevicesText.Firewall(Look([s_private], BlockedOnPrivate), canFix: false);
        var policy = DevicesText.Firewall(Firewall.Look([s_private], [], Engine, Port, localRulesIgnored: true), canFix: false);
        var path = DevicesText.Firewall(Look([s_private]), canFix: false);

        Assert.Null(all.Button);
        Assert.Contains("block all incoming connections", all.Note, StringComparison.Ordinal);
        Assert.Null(rule.Button);
        Assert.Contains("A firewall rule blocks it (\"NeonSift.Engine\"), and NeonSift removes no rules.", rule.Note, StringComparison.Ordinal);
        Assert.Null(policy.Button);
        Assert.Contains("ignore firewall rules made on it", policy.Note, StringComparison.Ordinal);
        Assert.Null(path.Button);
        Assert.Contains("Windows Security", path.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_firewall_that_is_not_in_the_way_claims_no_more_than_that()
    {
        var view = DevicesText.Firewall(Look([new(FirewallNets.Private, On: false)]), canFix: false);

        Assert.Null(view.Problem);
        Assert.Null(view.Button);
        Assert.StartsWith("Windows Firewall is not stopping paired devices.", view.Note, StringComparison.Ordinal);
        Assert.Contains("another security program", view.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void After_the_change_the_screen_says_what_was_read_and_not_what_was_hoped()
    {
        var open = Look([s_private], AllowedOnPublic.Replace("Profile=Public", "Profile=Private", StringComparison.Ordinal));
        var publicStillShut = Look([s_private, s_public], AllowedOnPublic.Replace("Profile=Public", "Profile=Private", StringComparison.Ordinal));
        var shut = Look([s_private]);

        Assert.Equal("Windows Firewall now lets paired devices reach NeonSift.", DevicesText.Allowed(open, failed: false, FirewallNets.Private, Log));
        Assert.Equal("Windows Firewall now lets paired devices reach NeonSift on a Private network.", DevicesText.Allowed(publicStillShut, failed: false, FirewallNets.Private, Log));
        Assert.Equal("Windows Firewall was changed, but it still stops other devices on a Private network.", DevicesText.Allowed(shut, failed: false, FirewallNets.Private, Log));
        Assert.Equal("Windows Firewall could not be changed. See the log.", DevicesText.Allowed(shut, failed: true, FirewallNets.Private, Log));
        Assert.Equal("Windows Firewall could not be changed. See the log.", DevicesText.Allowed(null, failed: true, FirewallNets.Private, Log));
        Assert.Equal("Windows Firewall was changed, but NeonSift could not read it again.", DevicesText.Allowed(null, failed: false, FirewallNets.Private, Log));
        // The command said it failed, and the firewall says otherwise: what was read is what is said.
        Assert.Equal("Windows Firewall now lets paired devices reach NeonSift.", DevicesText.Allowed(open, failed: true, FirewallNets.Private, Log));
    }
}
