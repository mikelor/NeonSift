using System.Security.Cryptography;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace NeonSift.Maui.Services;

/// <summary>
/// One app per data folder. Two would mean two engines writing one catalog. A second copy
/// brings the first one's window forward and ends.
/// </summary>
internal static class SingleInstance
{
    // Held for the life of the process; Windows releases it when the process ends.
    private static Mutex? s_held;

    /// <summary>True when this is the only copy using <paramref name="dataDirectory"/>.</summary>
    public static bool TryClaim(string dataDirectory)
    {
        var folder = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        var name = "NeonSift-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)).AsSpan(0, 12));
        var mutex = new Mutex(initiallyOwned: true, name, out var created);
        if (created)
        {
            s_held = mutex;
            return true;
        }

        mutex.Dispose();
        return false;
    }

    /// <summary>Brings the first copy's window to the front, restoring it if it is minimised.</summary>
    public static unsafe void ShowTheOther()
    {
        fixed (char* title = App.AppWindowTitle)
        {
            var window = PInvoke.FindWindow(default, new PCWSTR(title));
            if (window.IsNull)
            {
                return;
            }

            if (PInvoke.IsIconic(window))
            {
                PInvoke.ShowWindow(window, SHOW_WINDOW_CMD.SW_RESTORE);
            }

            PInvoke.SetForegroundWindow(window);
        }
    }

    /// <summary>Whether this app's window is the one the person is using now.</summary>
    public static unsafe bool IsInFront()
    {
        fixed (char* title = App.AppWindowTitle)
        {
            var window = PInvoke.FindWindow(default, new PCWSTR(title));
            return !window.IsNull && window == PInvoke.GetForegroundWindow();
        }
    }
}
