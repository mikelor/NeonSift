using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>Which server the map's pictures come from, as a dialog over the window. What it says is <see cref="MapText"/>'s.</summary>
internal static class MapDialogs
{
    /// <summary>
    /// Asks for another map server, or for OpenStreetMap's again when another is in use. What the
    /// engine finds wrong with an address is said in the dialog, which stays. The map is off
    /// afterwards, until the person is asked about that server. Null when nothing was changed.
    /// </summary>
    public static async Task<MapSetup?> ChooseServerAsync(XamlRoot root, Backend backend, MapSetup now)
    {
        if (AlbumDialogs.IsOpen)
        {
            return null;
        }

        var address = new TextBox
        {
            Header = MapText.ServerAddress,
            PlaceholderText = "https://tiles.example.com/{z}/{x}/{y}.png",
            Text = now.IsOwnServer ? now.Address ?? "" : "",
            IsSpellCheckEnabled = false,
            MaxLength = 2000,
        };
        var credit = new TextBox { Header = MapText.ServerCredit, Text = now.IsOwnServer ? now.Credit : "", MaxLength = 200 };
        var problem = AlbumDialogs.Problem();
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(new TextBlock { Text = MapText.AnotherServer, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(address);
        panel.Children.Add(credit);
        panel.Children.Add(problem);

        var dialog = AlbumDialogs.Dialog(root, MapText.ServerHeading, new ScrollViewer { Content = panel }, MapText.ServerUse);
        if (now.IsOwnServer)
        {
            dialog.SecondaryButtonText = MapText.ServerBack;
        }

        MapSetup? changed = null;
        dialog.PrimaryButtonClick += async (_, args) => await TryAsync(args, address.Text.Trim().Length == 0
            ? null
            : new MapServerChoice(address.Text.Trim(), string.IsNullOrWhiteSpace(credit.Text) ? null : credit.Text.Trim()), typed: true);
        dialog.SecondaryButtonClick += async (_, args) => await TryAsync(args, null, typed: false);
        await AlbumDialogs.ShowAsync(dialog);
        return changed;

        async Task TryAsync(ContentDialogButtonClickEventArgs args, MapServerChoice? choice, bool typed)
        {
            var closing = args.GetDeferral();
            try
            {
                var wrong = typed && choice is null ? MapText.NoAddress : await ChangeAsync(backend, async () => changed = await backend.Client.UseMapServerAsync(choice, backend.Closing));
                if (wrong is not null)
                {
                    args.Cancel = true;
                    problem.Visibility = Visibility.Visible;
                    Live.Say(problem, wrong);
                }
            }
            finally
            {
                closing.Complete();
            }
        }
    }

    /// <summary>Changes something about the map. What to say when it could not be, or null when it was; never throws.</summary>
    public static async Task<string?> ChangeAsync(Backend backend, Func<Task> change)
    {
        try
        {
            await change();
            return null;
        }
        catch (NeonSiftApiException refused)
        {
            return refused.Message;
        }
        catch (OperationCanceledException) when (backend.Closing.IsCancellationRequested)
        {
            return "";
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("The map could not be changed", ex);
            return MapText.NotAnswering;
        }
        catch (Exception ex)
        {
            backend.Report("The map could not be changed", ex);
            return $"That did not work. {Backend.SeeLog}";
        }
    }
}
