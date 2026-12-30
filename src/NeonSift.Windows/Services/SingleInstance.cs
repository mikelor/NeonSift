using NeonSift.EngineHost;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace NeonSift.WindowsApp.Services;

/// <summary>
/// One app per data folder. Two would mean two engines writing one catalog. A second copy
/// brings the first one's window forward and ends.
/// </summary>
internal static class SingleInstance
{
    // Held for the life of the process; Windows releases it when the process ends.
    private static Mutex? s_held;

    // The class of a WinUI 3 top-level window. With the title it tells NeonSift's window
    // from, say, an Explorer window open on a folder called NeonSift, which has the same title.
    private const string WindowClass = "WinUIDesktopWin32WindowClass";

    /// <summary>The window's title. A second copy of the app finds the first by it.</summary>
    public const string WindowTitle = "NeonSift";

    /// <summary>This copy's own window, once it has one.</summary>
    public static nint OwnWindow { get; set; }

    /// <summary>True when this is the only copy using <paramref name="dataDirectory"/>.</summary>
    public static bool TryClaim(string dataDirectory)
    {
        var mutex = new Mutex(initiallyOwned: true, InstanceNames.For(dataDirectory), out var created);
        if (created)
        {
            s_held = mutex;
            return true;
        }

        mutex.Dispose();
        return false;
    }

    /// <summary>
    /// Brings the first copy's window to the front, restoring it if it is minimized. The
    /// first copy may still be on its way to having a window, so it is looked for a few times.
    /// </summary>
    public static void ShowTheOther()
    {
        for (var tries = 0; tries < 30; tries++)
        {
            var window = Find();
            if (!window.IsNull)
            {
                if (PInvoke.IsIconic(window))
                {
                    PInvoke.ShowWindow(window, SHOW_WINDOW_CMD.SW_RESTORE);
                }

                PInvoke.SetForegroundWindow(window);
                return;
            }

            Thread.Sleep(100);
        }
    }

    private static unsafe HWND Find()
    {
        fixed (char* title = WindowTitle)
        fixed (char* windowClass = WindowClass)
        {
            return PInvoke.FindWindow(new PCWSTR(windowClass), new PCWSTR(title));
        }
    }

    /// <summary>Whether this app's window is the one the person is using now.</summary>
    public static bool IsInFront() => OwnWindow != 0 && PInvoke.GetForegroundWindow() == (HWND)OwnWindow;
}
