using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace NeonSift.WindowsApp.Services;

/// <summary>
/// Gives the window the pictures Windows should draw for it at the sizes it draws them.
/// Left alone, the window carries one 48 px picture of the full mark, which Windows shrinks
/// for the task bar, and the full mark is a blur below 48 px. The app's icon file has the
/// small mark for those sizes (docs/brand): this asks for the size that will be shown, so
/// the right one is chosen.
/// </summary>
internal static class WindowIcon
{
    // The icon a .NET executable is given: IDI_APPLICATION.
    private const int IconResource = 32512;

    // In pixels at 100 percent: the title-bar size, and the size Windows 11 draws on the task bar.
    private const int Small = 16;
    private const int TaskBar = 24;

    /// <summary>The side, in real pixels, of an icon drawn <paramref name="at100Percent"/> pixels wide on a screen at <paramref name="dpi"/>.</summary>
    internal static int SideFor(int at100Percent, uint dpi) => (int)Math.Round(at100Percent * (dpi == 0 ? 96 : dpi) / 96.0);

    public static void Apply(nint window)
    {
        var hwnd = new HWND(window);
        var dpi = PInvoke.GetDpiForWindow(hwnd);
        Set(hwnd, PInvoke.ICON_SMALL, SideFor(Small, dpi));
        Set(hwnd, PInvoke.ICON_BIG, SideFor(TaskBar, dpi));
    }

    private static unsafe void Set(HWND window, uint which, int side)
    {
        // Not shared and never freed: the window uses it for as long as the process lives.
        var icon = PInvoke.LoadImage(PInvoke.GetModuleHandle((PCWSTR)null), new PCWSTR((char*)IconResource),
            GDI_IMAGE_TYPE.IMAGE_ICON, side, side, IMAGE_FLAGS.LR_DEFAULTCOLOR);
        if (!icon.IsNull)
        {
            PInvoke.SendMessage(window, PInvoke.WM_SETICON, new WPARAM(which), new LPARAM((nint)icon.Value));
        }
    }
}
