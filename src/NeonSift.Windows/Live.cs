using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace NeonSift.WindowsApp;

/// <summary>
/// Says a line of text aloud as well as showing it. A screen reader does not read a line
/// because its words changed: it is told. The peer is made when there is none yet, as for a
/// line that was hidden until now, so the first thing said is said too.
/// </summary>
internal static class Live
{
    public static void Say(TextBlock line, string said)
    {
        line.Text = said;
        if (said.Length > 0)
        {
            (FrameworkElementAutomationPeer.FromElement(line) ?? FrameworkElementAutomationPeer.CreatePeerForElement(line))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}
