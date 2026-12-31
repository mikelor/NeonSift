using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using NeonSift.Presentation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.WindowsFirewall;
using Windows.Win32.System.Com;

namespace NeonSift.WindowsApp.Services;

/// <summary>
/// Windows Firewall as this computer has it: which kinds of network it is on, how the
/// firewall is set for each, and its rules. Reading needs no permission; what the rules mean
/// is <see cref="Firewall"/>, which is tested. Changing is one command run with an
/// administrator's permission, which Windows asks the person for itself.
/// </summary>
internal static class WindowsFirewall
{
    // shortcut: the rules are read from the registry, where Windows keeps each as a line of
    // text, because walking INetFwPolicy2.Rules through raw COM (an enumerator of variants,
    // a dozen calls a rule) is a great deal of unsafe code for the same facts. Windows does
    // not document the text. A line that is not understood is left out by FirewallRule.Parse,
    // so if Windows changes it the screen errs toward saying the firewall is in the way; the
    // answer then is to read INetFwPolicy2.Rules here instead.
    private const string Rules = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
    private const string PolicyRules = @"SOFTWARE\Policies\Microsoft\WindowsFirewall\FirewallRules";
    private const int Cancelled = 1223;     // ERROR_CANCELLED: No was the answer to Windows' question

    /// <summary>
    /// Whether the firewall lets other devices reach a program on a port. Throws when Windows
    /// would not say, which the caller notes and says nothing about on the screen. Takes a
    /// moment, so not for the thread the window is drawn on.
    /// </summary>
    public static FirewallCheck Look(string program, int port)
    {
        var (nets, localRulesIgnored) = Current();
        return Firewall.Look(nets, Read(Rules, fromPolicy: false).Concat(Read(PolicyRules, fromPolicy: true)), program, port, localRulesIgnored);
    }

    /// <summary>
    /// Runs the command with an administrator's permission and waits for it to end. False
    /// when the person answered No to Windows' question, so nothing was changed; throws when
    /// the command ran and said it failed.
    /// </summary>
    public static async Task<bool> ChangeAsync(FirewallCommand command, CancellationToken ct)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(command.File, command.Arguments)
            {
                UseShellExecute = true,     // what lets Windows ask for permission
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process is null)
            {
                throw new InvalidOperationException($"{command.File} was not started.");
            }

            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? true : throw new InvalidOperationException($"{command.File} ended with {process.ExitCode}.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Cancelled)
        {
            return false;
        }
    }

    private static List<FirewallRule> Read(string key, bool fromPolicy)
    {
        var rules = new List<FirewallRule>();
        using var store = Registry.LocalMachine.OpenSubKey(key);
        if (store is null)
        {
            return rules;       // no policy has set any, which is the usual case
        }

        foreach (var name in store.GetValueNames())
        {
            // A path may be kept as %SystemRoot%\… : compared as the folder it stands for.
            if (store.GetValue(name) is string text && FirewallRule.Parse(Environment.ExpandEnvironmentVariables(text), fromPolicy) is { } rule)
            {
                rules.Add(rule);
            }
        }

        return rules;
    }

    /// <summary>
    /// The kinds of network this computer is on and how the firewall is set for each, and
    /// whether policy has Windows ignore the rules made on this computer.
    /// </summary>
    private static unsafe (List<FirewallNet> Nets, bool LocalRulesIgnored) Current()
    {
        // The firewall is asked through COM, which a thread has to join first. A thread that
        // joined already, in whatever way, is as good.
        var joined = PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED);
        try
        {
            var policyClass = new Guid("E2B3C97F-6AE1-41AC-817A-F6F92166D7DD");     // HNetCfg.FwPolicy2
            var asked = INetFwPolicy2.IID_Guid;
            INetFwPolicy2* policy = null;
            PInvoke.CoCreateInstance(&policyClass, null, CLSCTX.CLSCTX_INPROC_SERVER, &asked, (void**)&policy).ThrowOnFailure();
            try
            {
                var nets = new List<FirewallNet>();
                foreach (var net in Firewall.Each((FirewallNets)policy->CurrentProfileTypes))
                {
                    var kind = (NET_FW_PROFILE_TYPE2)(int)net;
                    nets.Add(new(
                        net,
                        policy->get_FirewallEnabled(kind) != VARIANT_BOOL.VARIANT_FALSE,
                        policy->get_BlockAllInboundTraffic(kind) != VARIANT_BOOL.VARIANT_FALSE,
                        policy->get_DefaultInboundAction(kind) == NET_FW_ACTION.NET_FW_ACTION_ALLOW));
                }

                return (nets, policy->LocalPolicyModifyState == NET_FW_MODIFY_STATE.NET_FW_MODIFY_STATE_GP_OVERRIDE);
            }
            finally
            {
                policy->Release();
            }
        }
        finally
        {
            if (joined.Succeeded)
            {
                PInvoke.CoUninitialize();
            }
        }
    }
}
