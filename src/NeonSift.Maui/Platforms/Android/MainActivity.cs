using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Maui;

/// <summary>
/// The app's one screen. It is also what a pairing link opens (the QR the computer shows
/// holds one): the link is handed to the connection, which does nothing with it until the
/// person agrees on screen, since any app or page can open such a link.
/// </summary>
[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = PairingLink.Scheme,
    DataHost = "pair")]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Take(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Take(intent);
    }

    private static void Take(Intent? intent)
    {
        // Opening the app again from the list of recent apps hands over the link it was
        // first opened with, by then spent or expired: that is not someone scanning a code.
        if (intent is { Action: Intent.ActionView, DataString: { } link } && !intent.Flags.HasFlag(ActivityFlags.LaunchedFromHistory))
        {
            IPlatformApplication.Current?.Services.GetService<RemoteConnection>()?.Offer(link);

            // Taken once: the activity made again (a rotation, a theme change) does not offer it twice.
            intent.SetData(null);
        }
    }
}
