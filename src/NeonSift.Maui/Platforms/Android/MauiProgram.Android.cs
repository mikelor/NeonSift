using NeonSift.Client;
using NeonSift.Maui.Services;
using NeonSift.Presentation;

namespace NeonSift.Maui;

public static partial class MauiProgram
{
    private static partial void AddPlatform(IServiceCollection services)
    {
        // The phone holds no library and starts no engine: it is a paired device of an
        // engine on another machine, reached over that engine's network listener.
        services.AddSingleton<IConnectionStore, SecureConnectionStore>();
        services.AddSingleton(provider =>
        {
            var connection = new RemoteConnection(
                provider.GetRequiredService<IConnectionStore>(), mayUseNetwork: LocalNetworkPermission.AskAsync);

            // The screen says only that the computer did not answer. Why goes to the phone's
            // own log (logcat), which holds no token: the exception names the address at most.
            connection.AddressFailed += (host, exception) =>
                Android.Util.Log.Warn("NeonSift", $"The computer did not answer at {host}: {exception}");
            return connection;
        });

        // The page asks for pictures at an address the web view answers itself (ThumbnailBridge).
        services.AddSingleton<INeonSiftClient>(provider =>
            new NeonSiftHttpClient(provider.GetRequiredService<RemoteConnection>().Client, thumbnailBase: ThumbnailBridge.Base, mapTileBase: ThumbnailBridge.MapBase));
        services.AddSingleton<ThumbnailBridge>();
        services.AddSingleton<MapTileRequests>();
    }
}
