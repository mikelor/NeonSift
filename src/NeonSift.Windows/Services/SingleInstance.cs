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

    // The name of the claimed data folder. It is also a mark on this copy's window, which is how
    // another copy on the same folder finds it among the windows of copies on other folders.
    private static string? s_name;

    // The class of a WinUI 3 top-level window. With the title it tells NeonSift's window
    // from, say, an Explorer window open on a folder called NeonSift, which has the same title.
    private const string WindowClass = "WinUIDesktopWin32WindowClass";

    /// <summary>The window's title, and part of how a second copy of the app finds the first.</summary>
    public const string WindowTitle = "NeonSift";

    /// <summary>This copy's own window, once it has one.</summary>
    public static nint OwnWindow { get; private set; }

    /// <summary>True when this is the only copy using <paramref name="dataDirectory"/>.</summary>
    public static bool TryClaim(string dataDirectory)
    {
        var name = InstanceNames.For(dataDirectory);
        var mutex = new Mutex(initiallyOwned: true, name, out var created);
        if (created)
        {
            s_name = name;
            s_held = mutex;
            return true;
        }

        mutex.Dispose();
        return false;
    }

    /// <summary>Says which window is this copy's, and marks it with the data folder it is on.</summary>
    public static void Own(nint window)
    {
        OwnWindow = window;
        if (s_name is not null)
        {
            PInvoke.SetProp((HWND)window, s_name, (HANDLE)(nint)1);
        }
    }

    /// <summary>
    /// Brings the window of the copy on <paramref name="dataDirectory"/> to the front, restoring it if it is minimized. The
    /// first copy may still be on its way to having a window, so it is looked for a few times.
    /// </summary>
    public static void ShowTheOther(string dataDirectory)
    {
        var name = InstanceNames.For(dataDirectory);
        for (var tries = 0; tries < 30; tries++)
        {
            var window = Find(name);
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

    private static unsafe HWND Find(string name)
    {
        fixed (char* title = WindowTitle)
        fixed (char* windowClass = WindowClass)
        {
            var window = HWND.Null;
            do
            {
                window = PInvoke.FindWindowEx(HWND.Null, window, new PCWSTR(windowClass), new PCWSTR(title));
            }
            while (!window.IsNull && PInvoke.GetProp(window, name).IsNull);

            return window;
        }
    }

    /// <summary>Whether this app's window is the one the person is using now.</summary>
    public static bool IsInFront() => OwnWindow != 0 && PInvoke.GetForegroundWindow() == (HWND)OwnWindow;
}
