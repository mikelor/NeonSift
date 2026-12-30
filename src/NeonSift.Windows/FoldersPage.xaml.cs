using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.Storage.Pickers;

namespace NeonSift.WindowsApp;

/// <summary>
/// The watched folders: what each holds and whether its drive is here, taking one out of the
/// catalog in two steps, scanning for changes, and adding one with Windows' own folder
/// picker. The counts and the connected marks follow the engine. The words are
/// <see cref="FoldersText"/>, which today's app uses too.
/// </summary>
public sealed partial class FoldersPage : UserControl
{
    private readonly Backend _backend;
    private readonly Latest _listing = new();
    private readonly Action _onContent;
    private readonly Action _onStatus;
    private bool _busy;         // adding or removing: one thing at a time

    internal FoldersPage(Backend backend)
    {
        _backend = backend;
        InitializeComponent();
        About.Text = FoldersText.About;
        Note.Text = "Loading…";

        // Raised on other threads, and for as long as the app runs: this screen listens only while it is shown.
        _onContent = () => DispatcherQueue.TryEnqueue(() => _ = ListAsync());
        _onStatus = () => DispatcherQueue.TryEnqueue(ShowScan);
        Loaded += (_, _) =>
        {
            backend.Library.ContentChanged += _onContent;
            backend.Library.StatusChanged += _onStatus;
            backend.Library.Start();
            _ = ListAsync();
        };
        Unloaded += (_, _) =>
        {
            backend.Library.ContentChanged -= _onContent;
            backend.Library.StatusChanged -= _onStatus;
            _listing.End();
        };
    }

    private async Task ListAsync()
    {
        if (_backend.Closing.IsCancellationRequested)
        {
            return;
        }

        var turn = _listing.Begin(_backend.Closing);
        try
        {
            var roots = await _backend.Client.GetRootsAsync(turn.Token);
            if (turn.IsLatest)
            {
                Show(roots);
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again meanwhile, the screen was left, or the window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note("The watched folders could not be listed", ex);
            if (turn.IsLatest)
            {
                Fail("The engine is not answering. It may be starting.");
            }
        }
        catch (Exception ex)
        {
            _backend.Report("The watched folders could not be shown", ex);
            if (turn.IsLatest)
            {
                Fail($"The folders could not be shown. {Backend.SeeLog}");
            }
        }
    }

    // What was listed before stays under the note: it is likely still so.
    private void Fail(string why)
    {
        Note.Text = why;
        Note.Visibility = Again.Visibility = Visibility.Visible;
    }

    /// <summary>The rows are kept for the folders that stay, so that a count that changes takes neither the keyboard nor a question half answered.</summary>
    private void Show(IReadOnlyList<RootInfo> roots)
    {
        Again.Visibility = Visibility.Collapsed;
        Note.Text = roots.Count == 0 ? "No folders yet." : "";
        Note.Visibility = roots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var rows = List.Children.OfType<FolderRow>().Where(row => row.Root is not null).ToDictionary(row => row.Root!.RootId);
        var volumes = _backend.Library.Volumes;
        List.Children.Clear();
        foreach (var root in roots)
        {
            if (!rows.TryGetValue(root.RootId, out var row))
            {
                row = new FolderRow();
                row.RemoveAsked += asked => _ = RemoveAsync(row, asked);
            }

            row.Show(root, volumes);
            List.Children.Add(row);
        }

        Scan.Visibility = roots.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowScan();
    }

    private void ShowScan()
    {
        var scanning = FoldersText.IsScanning(_backend.Library.Status, _backend.Library.IsConnected);
        Scan.IsEnabled = !scanning;
        Scan.Content = scanning ? "Scanning…" : "Scan for changes";
    }

    /// <summary>Settings is on the screen again after the photos. The list follows the engine meanwhile; this asks once more all the same.</summary>
    internal void Shown() => _ = ListAsync();

    private void OnAgain(object sender, RoutedEventArgs e) => _ = ListAsync();

    private async void OnScan(object sender, RoutedEventArgs e) =>
        await DoAsync(() => _backend.Client.StartScanAsync(_backend.Closing), "A scan could not be started");

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        // One picker at a time: the button is off from the click, not only once a folder is chosen.
        Choose.IsEnabled = false;
        string? chosen;
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add("*");

            // A desktop app has to say which window the dialog belongs to.
            WinRT.Interop.InitializeWithWindow.Initialize(picker, SingleInstance.OwnWindow);
            chosen = (await picker.PickSingleFolderAsync())?.Path;
        }
        catch (Exception ex)
        {
            _backend.Report("The folder picker could not be opened", ex);
            Said.Text = $"Windows could not show its folder picker. {Backend.SeeLog}";
            return;
        }
        finally
        {
            Choose.IsEnabled = true;
        }

        // What the person chose goes to the engine, which checks it as it checks any path.
        if (chosen is { Length: > 0 })
        {
            Choose.Content = "Adding…";
            await DoAsync(() => _backend.Client.AddRootAsync(chosen, _backend.Closing), "A folder could not be added");
            Choose.Content = "Choose a folder…";
        }
    }

    private async Task RemoveAsync(FolderRow row, RootInfo root)
    {
        if (!await DoAsync(() => _backend.Client.RemoveRootAsync(root.RootId, _backend.Closing), "A folder could not be removed"))
        {
            row.Again();
            return;
        }

        Choose.Focus(FocusState.Programmatic);      // the row that had the keyboard is gone
    }

    /// <summary>Asks the engine for a change, one at a time, and says what came of it when it did not work. True when it worked.</summary>
    private async Task<bool> DoAsync(Func<Task> change, string what)
    {
        if (_busy)
        {
            return false;
        }

        _busy = true;
        Choose.IsEnabled = false;
        Said.Text = "";
        try
        {
            await change();

            // The library's tree lists these folders too, and hears of nothing else when the
            // folder is empty. A scan started is no change to them, and asking again is harmless.
            _backend.Library.FoldersChanged();
            await ListAsync();
            return true;
        }
        catch (OperationCanceledException) when (_backend.Closing.IsCancellationRequested)
        {
            return false;       // the window is closing
        }
        catch (NeonSiftApiException ex)
        {
            Said.Text = FoldersText.Explain(ex.Error);      // the engine answered, and said why not
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note(what, ex);
            Said.Text = "The engine is not answering. It may be starting; try again in a moment.";
        }
        catch (Exception ex)
        {
            _backend.Report(what, ex);
            Said.Text = $"That did not work. {Backend.SeeLog}";
        }
        finally
        {
            _busy = false;
            Choose.IsEnabled = true;
        }

        return false;
    }
}
