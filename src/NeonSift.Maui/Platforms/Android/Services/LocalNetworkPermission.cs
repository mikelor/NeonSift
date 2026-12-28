namespace NeonSift.Maui.Services;

/// <summary>
/// Android 17's question to the person: may this app find and connect to devices on the
/// local network? Without a yes every connection to the computer times out, as if nothing
/// were there. Earlier versions of Android have no such question and need no answer.
/// </summary>
internal sealed class LocalNetworkPermission : Permissions.BasePlatformPermission
{
    private const string Name = "android.permission.ACCESS_LOCAL_NETWORK";

    public override (string androidPermission, bool isRuntime)[] RequiredPermissions => [(Name, true)];

    /// <summary>Whether the app may use the local network, asking the person when Android has not been told yet.</summary>
    public static async Task<bool> AskAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(37))
        {
            return true;
        }

        if (await Permissions.CheckStatusAsync<LocalNetworkPermission>().ConfigureAwait(false) == PermissionStatus.Granted)
        {
            return true;
        }

        // The question is a system dialog, which only the main thread may raise.
        var answer = await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<LocalNetworkPermission>).ConfigureAwait(false);
        return answer == PermissionStatus.Granted;
    }
}
