using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>
/// The two questions tags ask: which tags some photos have, with a box to add one and a
/// button on each to take it off; and every tag there is, to rename one or remove it from
/// every photo. Each change is made as it is asked for, and the dialog stays to say what
/// came of it. What they say is <see cref="TagsText"/>'s, which is tested.
/// </summary>
internal static class TagDialogs
{
    /// <summary>
    /// Shows the tags on photos, to add one or take one off. Nothing leaves this: what goes
    /// wrong is said, and is in the log.
    /// </summary>
    /// <param name="pages">The list the photos are in, for when all of it is meant.</param>
    /// <param name="after">What the screen does once tags changed.</param>
    public static async Task AskAsync(XamlRoot root, Backend backend, PhotoPages? pages, PhotoTargets targets, Action<string> say, Func<Task> after)
    {
        if (targets.Asked == 0 || AlbumDialogs.IsOpen)
        {
            return;
        }

        try
        {
            say(targets.FromTheStart ? TagsText.Working : "");
            var ids = await AlbumPhotos.IdsAsync(pages, targets, backend.Closing);
            say("");
            if (ids.Count > 0 && await EditAsync(root, backend, ids))
            {
                await after();
            }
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
            backend.Note("The photos' tags could not be shown", ex);
            say(AlbumsText.Failure(TagsText.ListFailed, null));
        }
        catch (Exception ex)
        {
            backend.Report("The photos' tags could not be shown", ex);
            say(AlbumsText.Failure(TagsText.ListFailed, Backend.SeeLog));
        }
    }

    /// <summary>Shows the tags on photos and changes them. True when something was changed.</summary>
    /// <param name="ids">The photos, all of them.</param>
    public static async Task<bool> EditAsync(XamlRoot root, Backend backend, IReadOnlyList<long> ids)
    {
        if (AlbumDialogs.IsOpen || ids.Count == 0)
        {
            return false;
        }

        var photos = ids.Count;
        var changed = false;
        IReadOnlyList<TagInfo> on = [];
        IReadOnlyList<TagInfo> all = [];

        var rows = new StackPanel { Spacing = 4 };
        AutomationProperties.SetName(rows, TagsText.Command);
        var box = new AutoSuggestBox { Header = TagsText.AddLabel, PlaceholderText = TagsText.Placeholder, MaxSuggestionListHeight = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
        var add = new Button { Content = TagsText.AddButton, VerticalAlignment = VerticalAlignment.Bottom, IsEnabled = false };
        var adding = new Grid { ColumnSpacing = 8 };
        adding.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        adding.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(add, 1);
        adding.Children.Add(box);
        adding.Children.Add(add);
        var said = Quiet();
        var problem = AlbumDialogs.Problem();

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(adding);
        panel.Children.Add(said);
        panel.Children.Add(problem);
        panel.Children.Add(Muted(TagsText.FilesStay));

        var dialog = AlbumDialogs.Dialog(root, TagsText.Heading(photos), panel, "");
        dialog.CloseButtonText = TagsText.Done;
        dialog.DefaultButton = ContentDialogButton.None;     // Enter in the box adds the tag; it does not close the question

        void Render()
        {
            rows.Children.Clear();
            if (on.Count == 0)
            {
                rows.Children.Add(Muted(TagsText.NoneOn(photos)));
            }

            foreach (var tag in on)
            {
                var off = new Button { Content = "Take off", Padding = new Thickness(10, 3, 10, 3) };
                AutomationProperties.SetName(off, TagsText.TakeOff(tag, photos));
                off.Click += async (_, _) =>
                {
                    off.IsEnabled = false;
                    await DoAsync(async () =>
                    {
                        if (await TagPhotos.RemoveAsync(backend.Client, tag.TagId, ids, backend.Closing) is not { } change)
                        {
                            return TagsText.Gone;
                        }

                        changed |= change.Changed > 0;
                        return TagsText.Removed(change, tag.Name);
                    });
                    box.Focus(FocusState.Programmatic);     // the button pressed is gone with its tag
                };
                rows.Children.Add(Row(TagsText.On(tag, photos), off));
            }
        }

        async Task LoadAsync()
        {
            on = await TagPhotos.OfAsync(backend.Client, ids, backend.Closing);
            all = await backend.Client.GetTagsAsync(backend.Closing);
            Render();
        }

        // One change, or the first listing: what came of it is said, and what went wrong is said in its place.
        async Task DoAsync(Func<Task<string>> work)
        {
            problem.Visibility = Visibility.Collapsed;
            string? wrong;
            try
            {
                var outcome = await work();
                await LoadAsync();
                Live.Say(said, outcome);
                return;
            }
            catch (OperationCanceledException)
            {
                return;     // the window is closing
            }
            catch (NeonSiftApiException refused)
            {
                wrong = TagsText.Refusal(refused, box.Text);
            }
            catch (Exception ex) when (Retries.IsPassing(ex))
            {
                backend.Note("Tags could not be read or changed", ex);
                wrong = TagsText.NotAnswering;
            }
            catch (Exception ex)
            {
                backend.Report("Tags could not be read or changed", ex);
                wrong = TagsText.Failed(Backend.SeeLog);
            }

            said.Text = "";
            Render();       // a button that was pressed is there to press again
            problem.Visibility = Visibility.Visible;
            Live.Say(problem, wrong);
        }

        async Task AddAsync(string typed)
        {
            if (TagsText.NameProblem(typed) is { } wrong)
            {
                said.Text = "";
                problem.Visibility = Visibility.Visible;
                Live.Say(problem, wrong);
                return;
            }

            add.IsEnabled = false;
            await DoAsync(async () =>
            {
                var change = await TagPhotos.AddAsync(backend.Client, typed.Trim(), ids, backend.Closing);
                changed |= change.Changed > 0;
                box.Text = "";
                return TagsText.Added(change, change.Tag?.Name ?? typed.Trim());
            });
            add.IsEnabled = !string.IsNullOrWhiteSpace(box.Text);
            box.Focus(FocusState.Programmatic);
        }

        // A list of its own: the box takes a List, and not every read-only list the compiler makes.
        void Suggest() => box.ItemsSource = new List<string>(TagsText.Suggestions(all, on, box.Text, photos));
        box.TextChanged += (_, args) =>
        {
            add.IsEnabled = !string.IsNullOrWhiteSpace(box.Text);
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                Suggest();
            }
        };
        box.GotFocus += (_, _) => Suggest();
        box.QuerySubmitted += (sender, args) => _ = AddAsync(args.ChosenSuggestion as string ?? args.QueryText);
        add.Click += (_, _) => _ = AddAsync(box.Text);
        dialog.Opened += (_, _) =>
        {
            rows.Children.Add(Muted(TagsText.Working));
            _ = DoAsync(() => Task.FromResult(""));
            box.Focus(FocusState.Programmatic);
        };

        await AlbumDialogs.ShowAsync(dialog);
        return changed;
    }

    /// <summary>Shows every tag, to rename one or remove it from every photo. Says what was renamed and what removed.</summary>
    public static async Task<(bool Changed, IReadOnlyList<long> Removed)> ManageAsync(XamlRoot root, Backend backend)
    {
        var removed = new List<long>();
        var changed = false;
        if (AlbumDialogs.IsOpen)
        {
            return (false, removed);
        }

        IReadOnlyList<TagInfo> all = [];
        (long Tag, bool Removing)? asked = null;      // the tag being renamed, or being removed in its second step
        var rows = new StackPanel { Spacing = 4 };
        AutomationProperties.SetName(rows, TagsText.Command);
        var said = Quiet();
        var problem = AlbumDialogs.Problem();
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(Muted(TagsText.ManageText));
        panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(said);
        panel.Children.Add(problem);

        var dialog = AlbumDialogs.Dialog(root, TagsText.ManageHeading, panel, "");
        dialog.CloseButtonText = TagsText.Done;
        dialog.DefaultButton = ContentDialogButton.None;

        void Focus(Control control) => control.Loaded += (_, _) => control.Focus(FocusState.Programmatic);

        // What was typed as a tag's new name, kept while the engine is asked: a name that is
        // refused is still in its box, beside the reason, to be changed and not typed again.
        string? draft = null;
        void Render(long? focus = null)
        {
            rows.Children.Clear();
            if (all.Count == 0)
            {
                rows.Children.Add(Muted(TagsText.ManageNone));
            }

            foreach (var tag in all)
            {
                if (asked is { Removing: false } renaming && renaming.Tag == tag.TagId)
                {
                    var name = new TextBox { Text = draft ?? tag.Name, Header = TagsText.NameLabel, MaxLength = TagInfo.MaxNameLength };
                    name.SelectAll();
                    var save = new Button { Content = TagsText.SaveButton, VerticalAlignment = VerticalAlignment.Bottom, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
                    var keep = new Button { Content = "Cancel", VerticalAlignment = VerticalAlignment.Bottom };
                    async Task SaveAsync()
                    {
                        var typed = name.Text;
                        if (TagsText.NameProblem(typed) is { } wrong)
                        {
                            Wrong(wrong);
                            return;
                        }

                        save.IsEnabled = false;
                        draft = typed;
                        await DoAsync(
                            async () =>
                            {
                                if (await backend.Client.RenameTagAsync(tag.TagId, typed.Trim(), backend.Closing) is not { } now)
                                {
                                    return TagsText.Gone;
                                }

                                changed = true;
                                return string.Equals(now.Name, tag.Name, StringComparison.Ordinal) ? "" : TagsText.Renamed(tag.Name, now.Name);
                            },
                            typed, tag.TagId);
                    }

                    save.Click += (_, _) => _ = SaveAsync();
                    name.KeyDown += (sender, e) =>
                    {
                        if (e.Key == Windows.System.VirtualKey.Enter)
                        {
                            e.Handled = true;
                            _ = SaveAsync();
                        }
                    };
                    keep.Click += (_, _) =>
                    {
                        (asked, draft) = (null, null);
                        Render(tag.TagId);
                    };
                    Focus(name);
                    rows.Children.Add(Row(name, save, keep));
                }
                else if (asked is { Removing: true } removing && removing.Tag == tag.TagId)
                {
                    var yes = new Button { Content = TagsText.RemoveEverywhereButton };
                    var no = new Button { Content = TagsText.KeepButton };
                    yes.Click += async (_, _) =>
                    {
                        yes.IsEnabled = false;
                        await DoAsync(
                            async () =>
                            {
                                if (!await backend.Client.DeleteTagAsync(tag.TagId, backend.Closing))
                                {
                                    return TagsText.Gone;
                                }

                                changed = true;
                                removed.Add(tag.TagId);
                                return TagsText.Deleted(tag.Name);
                            },
                            tag.Name, null);
                    };
                    no.Click += (_, _) =>
                    {
                        asked = null;
                        Render(tag.TagId);
                    };
                    Focus(no);      // the second step: keeping is what Enter does
                    var question = new TextBlock { Text = TagsText.RemoveQuestion(tag), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetLiveSetting(question, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
                    rows.Children.Add(Row(question, yes, no));
                }
                else
                {
                    var rename = new Button { Content = TagsText.RenameButton, Padding = new Thickness(10, 3, 10, 3) };
                    var remove = new Button { Content = TagsText.RemoveButton, Padding = new Thickness(10, 3, 10, 3) };
                    AutomationProperties.SetName(rename, TagsText.RenameOf(tag));
                    AutomationProperties.SetName(remove, TagsText.RemoveOf(tag));
                    rename.Click += (_, _) =>
                    {
                        (asked, draft) = ((tag.TagId, false), null);
                        Render();
                    };
                    remove.Click += (_, _) =>
                    {
                        asked = (tag.TagId, true);
                        Render();
                    };
                    if (focus == tag.TagId)
                    {
                        Focus(rename);
                    }

                    rows.Children.Add(Row(TagsText.Row(tag), rename, remove));
                }
            }
        }

        void Wrong(string wrong)
        {
            said.Text = "";
            problem.Visibility = Visibility.Visible;
            Live.Say(problem, wrong);
        }

        async Task DoAsync(Func<Task<string>> work, string typed, long? focus)
        {
            problem.Visibility = Visibility.Collapsed;
            string? wrong;
            try
            {
                var outcome = await work();
                all = await backend.Client.GetTagsAsync(backend.Closing);
                (asked, draft) = (null, null);
                Render(focus);
                Live.Say(said, outcome);
                if (focus is null || all.All(tag => tag.TagId != focus))
                {
                    dialog.Focus(FocusState.Programmatic);      // the row is gone
                }

                return;
            }
            catch (OperationCanceledException)
            {
                return;     // the window is closing
            }
            catch (NeonSiftApiException refused)
            {
                wrong = TagsText.Refusal(refused, typed);
            }
            catch (Exception ex) when (Retries.IsPassing(ex))
            {
                backend.Note("Tags could not be listed or changed", ex);
                wrong = TagsText.NotAnswering;
            }
            catch (Exception ex)
            {
                backend.Report("Tags could not be listed or changed", ex);
                wrong = TagsText.Failed(Backend.SeeLog);
            }

            Render();
            Wrong(wrong);
        }

        dialog.Opened += (_, _) =>
        {
            rows.Children.Add(Muted(TagsText.Working));
            _ = DoAsync(() => Task.FromResult(""), "", null);
        };

        await AlbumDialogs.ShowAsync(dialog);
        return (changed, removed);
    }

    // A line and, after it, what is done with it.
    private static Grid Row(string text, params Button[] buttons) =>
        Row(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, buttons);

    private static Grid Row(FrameworkElement first, params Button[] buttons)
    {
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(first);
        foreach (var button in buttons)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(button, row.ColumnDefinitions.Count - 1);
            row.Children.Add(button);
        }

        return row;
    }

    private static TextBlock Muted(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"],
    };

    // What came of a change, said aloud as it is shown.
    private static TextBlock Quiet()
    {
        var said = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(said, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        return said;
    }
}
