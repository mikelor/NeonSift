using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.System;

namespace NeonSift.WindowsApp;

/// <summary>
/// The screen of identical files (F2.11). It lists, and shows a file in Explorer, and does
/// nothing else: NeonSift never deletes or moves a file. What it says is
/// <see cref="DuplicatesText"/>'s and how its pages are fetched is <see cref="DuplicateList"/>'s,
/// both tested apart from any screen.
/// </summary>
public sealed partial class DuplicatesView : UserControl
{
    private readonly Latest _asking = new();
    private Backend? _backend;
    private PhotoFiles? _files;
    private DuplicateList? _list;

    public DuplicatesView()
    {
        InitializeComponent();
        Title.Text = DuplicatesText.Title;
        Promise.Message = DuplicatesText.Promise;
    }

    /// <summary>The screen was closed: the library is shown again.</summary>
    internal event Action? Closed;

    internal bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>Shows the screen and asks the engine afresh: what was listed last time may have changed since.</summary>
    internal void Open(Backend backend, PhotoFiles files)
    {
        (_backend, _files) = (backend, files);
        Visibility = Visibility.Visible;
        BackButton.Focus(FocusState.Programmatic);
        _ = StartAsync();
    }

    internal void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        _asking.End();
        Visibility = Visibility.Collapsed;
        Groups.Children.Clear();        // the pictures with them
        Closed?.Invoke();
    }

    private void OnBack(object sender, RoutedEventArgs e) => Close();

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnAgain(object sender, RoutedEventArgs e) => _ = StartAsync();

    private void OnMore(object sender, RoutedEventArgs e) => _ = MoreAsync(first: false);

    private Task StartAsync()
    {
        if (_backend is not { } backend)
        {
            return Task.CompletedTask;
        }

        _list = new DuplicateList(backend.Client);
        Groups.Children.Clear();
        (Summary.Text, Said.Visibility, More.Visibility, Message.Visibility, Reading.Visibility) =
            ("Looking…", Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed);
        return MoreAsync(first: true);
    }

    // Nothing may leave this: it is started from a button and not awaited.
    private async Task MoreAsync(bool first)
    {
        if (_backend is not { } backend || _list is not { } list)
        {
            return;
        }

        var turn = _asking.Begin(backend.Closing);
        try
        {
            More.IsEnabled = false;
            var added = await list.MoreAsync(turn.Token);
            if (!turn.IsLatest || list != _list)
            {
                return;
            }

            var reading = backend.Library.Status is { } status && DuplicatesText.IsReading(status);
            Summary.Text = (list.Totals is { } totals ? DuplicatesText.Summary(totals) : null) ?? "";
            foreach (var group in added)
            {
                var view = new DuplicateGroupView(group, Summary.Foreground);
                view.RevealAsked += copy => _ = RevealAsync(copy);
                Groups.Children.Add(view);
                _ = PictureAsync(view, backend, turn.Token);
            }

            if (list.Groups.Count == 0)
            {
                (MessageHeading.Text, MessageText.Text) = DuplicatesText.Nothing(reading);
                (Message.Visibility, Again.Visibility) = (Visibility.Visible, Visibility.Collapsed);
            }

            Reading.Text = DuplicatesText.StillReading;
            Reading.Visibility = reading && list.Groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            (More.Visibility, More.IsEnabled) = (list.HasMore ? Visibility.Visible : Visibility.Collapsed, true);
            if (!first && added.Count > 0 && Groups.Children[^added.Count] is DuplicateGroupView next)
            {
                next.StartBringIntoView();      // the button pressed has moved down, or gone
            }
        }
        catch (OperationCanceledException)
        {
            // Closed, asked again, or the window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("The identical files could not be listed", ex);
            Fail("The engine is not answering", "NeonSift could not ask which files are identical. Your photos are safe.", turn.IsLatest);
        }
        catch (Exception ex)
        {
            backend.Report("The identical files could not be shown", ex);
            Fail("The identical files could not be shown", Backend.SeeLog, turn.IsLatest);
        }
    }

    private void Fail(string heading, string text, bool latest)
    {
        if (!latest)
        {
            return;
        }

        More.IsEnabled = true;
        if (Groups.Children.Count > 0)
        {
            // What is listed stays. "Show more groups" is still there to press again.
            (Said.Text, Said.Visibility) = ($"{heading}. {text}", Visibility.Visible);
            return;
        }

        Summary.Text = "";
        (MessageHeading.Text, MessageText.Text) = (heading, text);
        (Message.Visibility, Again.Visibility) = (Visibility.Visible, Visibility.Visible);
    }

    private async Task PictureAsync(DuplicateGroupView view, Backend backend, CancellationToken token)
    {
        if (view.PictureKey is not { } key)
        {
            return;
        }

        try
        {
            var side = (int)Math.Ceiling(view.PictureSide * (XamlRoot?.RasterizationScale ?? 1));
            view.Show(backend.Pictures.Ready(key, side) ?? await backend.Pictures.LoadAsync(key, side, keep: false, token));
        }
        catch (OperationCanceledException)
        {
            // Closed by now.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("The picture of a group of identical files could not be fetched", ex);     // the files' names say which it is
        }
        catch (Exception ex)
        {
            backend.Report("The picture of a group of identical files could not be shown", ex);
        }
    }

    private async Task RevealAsync(Contracts.DuplicateCopy copy)
    {
        if (_backend is not { } backend || _files is not { } files)
        {
            return;
        }

        try
        {
            var problem = await files.RevealAsync(copy.Asset, backend.Closing);
            (Said.Text, Said.Visibility) = (problem ?? "", problem is null ? Visibility.Collapsed : Visibility.Visible);
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            backend.Report("A file could not be shown in Explorer", ex);
            (Said.Text, Said.Visibility) = ($"The file could not be shown in Explorer. {Backend.SeeLog}", Visibility.Visible);
        }
    }
}
