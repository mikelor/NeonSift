using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>
/// The questions albums ask: which album to add to, what to call one, and whether to delete
/// one. Each is a dialog over the window. What they say is <see cref="AlbumsText"/>'s, which
/// is tested; a name the engine refuses is said in the dialog, which stays open.
/// </summary>
internal static class AlbumDialogs
{
    private static bool s_open;     // Windows shows one dialog at a time and throws at a second

    /// <summary>Whether a question is up now: albums' or tags'. Another is not asked over it.</summary>
    internal static bool IsOpen => s_open;

    /// <summary>
    /// Asks which album, an existing one or a new one, and puts the photos in it. What is
    /// selected stays so: the person may want to do something else with the same photos.
    /// Nothing leaves this: what goes wrong is said, and is in the log.
    /// </summary>
    /// <param name="pages">The list the photos are in, for when all of it is meant.</param>
    /// <param name="not">The album the photos are shown in, which is not offered.</param>
    public static async Task AddAsync(XamlRoot root, Backend backend, PhotoPages? pages, PhotoTargets targets, long? not, Action<string> say)
    {
        if (targets.Asked == 0)
        {
            return;
        }

        try
        {
            if (await PickAsync(root, backend, targets.Asked, not) is not { } album)
            {
                return;
            }

            say(AlbumsText.Adding);
            var ids = await AlbumPhotos.IdsAsync(pages, targets, backend.Closing);
            say(ids.Count == 0 ? "" : AlbumsText.Added(await AlbumPhotos.AddAsync(backend.Client, album.AlbumId, ids, backend.Closing), album.Name));
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (ListChangedException)
        {
            say(LibraryText.StretchListChanged);
        }
        catch (Exception ex) when (ex is NeonSiftApiException || Retries.IsPassing(ex))
        {
            backend.Note("Photos could not be added to an album", ex);
            say(AlbumsText.Failure(AlbumsText.AddFailed, null));
        }
        catch (Exception ex)
        {
            backend.Report("Photos could not be added to an album", ex);
            say(AlbumsText.Failure(AlbumsText.AddFailed, Backend.SeeLog));
        }
    }

    /// <summary>
    /// Asks which album photos go in: one there is, or a new one, which is made before this
    /// returns. Null when the person thought better of it.
    /// </summary>
    /// <param name="not">The album the photos are shown in, which is not offered.</param>
    /// <exception cref="Exception">The albums could not be listed. The caller says so.</exception>
    public static async Task<AlbumInfo?> PickAsync(XamlRoot root, Backend backend, int photos, long? not)
    {
        if (s_open)
        {
            return null;
        }

        var albums = (await backend.Client.GetAlbumsAsync(backend.Closing)).Where(album => album.AlbumId != not).ToList();
        if (s_open)
        {
            return null;
        }

        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260 };
        AutomationProperties.SetName(list, "Albums");
        foreach (var album in albums)
        {
            list.Items.Add(new ListViewItem { Content = AlbumsText.Label(album), Tag = album });
        }

        var name = new TextBox { PlaceholderText = AlbumsText.NamePlaceholder, MaxLength = AlbumInfo.MaxNameLength };
        var problem = Problem();
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        if (albums.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = AlbumsText.ExistingLabel });
            panel.Children.Add(list);
        }

        panel.Children.Add(Labeled(name, AlbumsText.NewLabel(afterOthers: albums.Count > 0)));

        panel.Children.Add(problem);
        panel.Children.Add(new TextBlock
        {
            Text = AlbumsText.FilesStay,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
        });

        var dialog = Dialog(root, AlbumsText.AddHeading(photos), panel, AlbumsText.AddButton);
        dialog.IsPrimaryButtonEnabled = false;

        // One or the other: choosing an album empties the name, and typing a name lets go of the album.
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not null)
            {
                name.Text = "";
            }

            dialog.IsPrimaryButtonEnabled = AlbumsText.CanAdd(list.SelectedItem is not null, name.Text);
        };
        name.TextChanged += (_, _) =>
        {
            if (name.Text.Length > 0)
            {
                list.SelectedItem = null;
            }

            dialog.IsPrimaryButtonEnabled = AlbumsText.CanAdd(list.SelectedItem is not null, name.Text);
        };

        AlbumInfo? chosen = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if ((list.SelectedItem as ListViewItem)?.Tag is AlbumInfo album)
            {
                chosen = album;
                return;
            }

            var closing = args.GetDeferral();
            try
            {
                chosen = await TryAsync(name.Text, problem, backend, async typed => await backend.Client.CreateAlbumAsync(typed, backend.Closing));
                args.Cancel = chosen is null;
            }
            finally
            {
                closing.Complete();
            }
        };

        return await ShowAsync(dialog) == ContentDialogResult.Primary ? chosen : null;
    }

    /// <summary>Asks for a name, for a new album or one renamed, and gives it to <paramref name="apply"/>. Null when nothing was done.</summary>
    /// <param name="apply">Makes or renames the album. Null from it means the album is gone.</param>
    public static async Task<AlbumInfo?> NameAsync(XamlRoot root, Backend backend, string heading, string button, string was, Func<string, Task<AlbumInfo?>> apply)
    {
        if (s_open)
        {
            return null;
        }

        var name = new TextBox { Text = was, PlaceholderText = AlbumsText.NamePlaceholder, MaxLength = AlbumInfo.MaxNameLength, MinWidth = 360 };
        name.SelectAll();
        var problem = Problem();
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Labeled(name, AlbumsText.NameLabel));
        panel.Children.Add(problem);

        var dialog = Dialog(root, heading, panel, button);
        AlbumInfo? made = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var closing = args.GetDeferral();
            try
            {
                made = await TryAsync(name.Text, problem, backend, apply);
                args.Cancel = made is null;
            }
            finally
            {
                closing.Complete();
            }
        };

        return await ShowAsync(dialog) == ContentDialogResult.Primary ? made : null;
    }

    /// <summary>The second step of deleting an album: says that the photos stay. Cancel is what Enter does.</summary>
    public static async Task<bool> ConfirmDeleteAsync(XamlRoot root, AlbumInfo album)
    {
        if (s_open)
        {
            return false;
        }

        var dialog = Dialog(root, AlbumsText.DeleteHeading(album), new TextBlock { Text = AlbumsText.DeleteText(album), TextWrapping = TextWrapping.Wrap }, AlbumsText.DeleteButton);
        dialog.DefaultButton = ContentDialogButton.Close;
        return await ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    // A name tried: what is wrong with it is said under the box, and the dialog stays.
    private static async Task<AlbumInfo?> TryAsync(string typed, TextBlock problem, Backend backend, Func<string, Task<AlbumInfo?>> apply)
    {
        string? wrong;
        try
        {
            wrong = AlbumsText.NameProblem(typed);
            if (wrong is null)
            {
                if (await apply(typed.Trim()) is { } album)
                {
                    return album;
                }

                wrong = AlbumsText.Gone;
            }
        }
        catch (NeonSiftApiException refused)
        {
            wrong = AlbumsText.Refusal(refused, typed);
        }
        catch (OperationCanceledException)
        {
            return null;        // the window is closing
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("An album could not be named", ex);
            wrong = AlbumsText.NotAnswering;
        }
        catch (Exception ex)
        {
            backend.Report("An album could not be named", ex);
            wrong = AlbumsText.Failed(Backend.SeeLog);
        }

        problem.Visibility = Visibility.Visible;
        Live.Say(problem, wrong);
        return null;
    }

    internal static TextBlock Problem()
    {
        var problem = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AttentionBrush"],
        };
        AutomationProperties.SetLiveSetting(problem, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        return problem;
    }

    // A label that is seen and is the box's name to a screen reader.
    private static StackPanel Labeled(TextBox box, string label)
    {
        box.Header = label;
        var panel = new StackPanel();
        panel.Children.Add(box);
        return panel;
    }

    internal static ContentDialog Dialog(XamlRoot root, string heading, UIElement content, string button) => new()
    {
        XamlRoot = root,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        Title = heading,
        Content = content,
        PrimaryButtonText = button,
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Primary,
    };

    internal static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        s_open = true;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            s_open = false;
        }
    }
}
