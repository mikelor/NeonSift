using NeonSift.Client;

namespace NeonSift.Maui.Services;

/// <summary>
/// Keeps the phone's connection, with its token, in Android's store for secrets
/// (SecureStorage: encrypted with a key the Android Keystore holds, readable by this app only).
/// </summary>
internal sealed class SecureConnectionStore : IConnectionStore
{
    private const string Key = "neonsift.connection";

    public async Task<SavedConnection?> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return SavedConnection.TryParse(await SecureStorage.Default.GetAsync(Key).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is Java.Security.GeneralSecurityException or Java.IO.IOException or AggregateException)
        {
            // The keystore's key is gone (the phone was restored, or its lock was reset), so
            // what was saved cannot be read by anyone. The phone is not paired: said as that.
            SecureStorage.Default.Remove(Key);
            return null;
        }
    }

    public Task SaveAsync(SavedConnection connection, CancellationToken cancellationToken = default) =>
        SecureStorage.Default.SetAsync(Key, connection.ToJson());

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        SecureStorage.Default.Remove(Key);
        return Task.CompletedTask;
    }
}
