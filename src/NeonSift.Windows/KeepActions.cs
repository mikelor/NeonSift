using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.Storage.Pickers;

namespace NeonSift.WindowsApp;

/// <summary>
/// Albums and tags to a file, and from one (F2.14). The file is written and opened here, where
/// the person says in Windows' own pickers: the engine is given the file's text and no path.
/// What is said and decided is <see cref="KeepText"/>'s, which is tested.
/// </summary>
internal static class KeepActions
{
    /// <summary>Asks where, and writes the file there. Asks once more when the place is a folder NeonSift watches.</summary>
    /// <returns>What to say; null when the person thought better of it or the window is closing.</returns>
    public static async Task<string?> ExportAsync(XamlRoot root, Backend backend)
    {
        try
        {
            // Asked for first: with no engine there is nothing to choose a place for.
            var text = await backend.Client.ExportKeepAsync(backend.Closing);
            while (true)
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = KeepText.SuggestedName(DateOnly.FromDateTime(DateTime.Now)),
                    DefaultFileExtension = KeepText.Extension,
                };
                picker.FileTypeChoices.Add(KeepText.FileKind, new List<string> { KeepText.Extension });

                // A desktop app has to say which window the dialog belongs to.
                WinRT.Interop.InitializeWithWindow.Initialize(picker, SingleInstance.OwnWindow);
                var asked = DateTime.UtcNow;
                if ((await picker.PickSaveFileAsync())?.Path is not { Length: > 0 } path)
                {
                    return null;
                }

                var roots = await backend.Client.GetRootsAsync(backend.Closing);
                var volumes = await backend.Client.GetVolumesAsync(backend.Closing);
                if (KeepText.WatchedFolder(path, roots, volumes) is { } watched && !await SaveThereAsync(root, watched))
                {
                    Forget(path, asked);
                    continue;       // another place
                }

                await File.WriteAllTextAsync(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), backend.Closing);
                return KeepText.Exported(text, path);
            }
        }
        catch (OperationCanceledException)
        {
            return null;        // the window is closing
        }
        catch (Exception ex) when (ex is NeonSiftApiException || Retries.IsPassing(ex))
        {
            backend.Note("Albums and tags could not be exported", ex);
            return ex is NeonSiftApiException refused ? KeepText.ExportRefusal(refused) : KeepText.NotAnswering;
        }
        catch (Exception ex)
        {
            // The picker, or the disk: a folder that cannot be written to, a drive that went.
            backend.Report("Albums and tags could not be exported", ex);
            return AlbumsText.Failure(KeepText.ExportFailed, Backend.SeeLog);
        }
    }

    /// <summary>Asks which file, has the engine read it in, and shows what came of it, with every photo that could not be placed.</summary>
    /// <returns>What to say, and whether albums or tags may have changed; null when the person thought better of it.</returns>
    public static async Task<(string Said, bool Changed)?> ImportAsync(XamlRoot root, Backend backend, Action<string> working)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(KeepText.Extension);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, SingleInstance.OwnWindow);
            if ((await picker.PickSingleFileAsync())?.Path is not { Length: > 0 } path)
            {
                return null;
            }

            if (new FileInfo(path).Length > KeepText.MaxFileBytes)
            {
                return (KeepText.TooLarge, false);
            }

            working(KeepText.Working);
            var text = await File.ReadAllTextAsync(path, backend.Closing);
            var result = await backend.Client.ImportKeepAsync(text, backend.Closing);
            await ShowAsync(root, result);
            return (KeepText.Said(result), true);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (NeonSiftApiException refused)
        {
            backend.Note("A file of albums and tags was refused", refused);
            return (KeepText.Refusal(refused), false);
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("A file of albums and tags could not be read in", ex);
            return (KeepText.NotAnswering, false);
        }
        catch (Exception ex)
        {
            backend.Report("A file of albums and tags could not be read in", ex);
            return (AlbumsText.Failure(KeepText.ImportFailed, Backend.SeeLog), false);
        }
    }

    private static async Task<bool> SaveThereAsync(XamlRoot root, string watched)
    {
        var dialog = AlbumDialogs.Dialog(root, KeepText.WatchedHeading, new TextBlock { Text = KeepText.WatchedQuestion(watched), TextWrapping = TextWrapping.Wrap, MaxWidth = 420 }, KeepText.SaveThereButton);
        dialog.CloseButtonText = KeepText.ElsewhereButton;
        dialog.DefaultButton = ContentDialogButton.Close;       // NeonSift does not write there unless asked: Enter chooses another place
        return await AlbumDialogs.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    // Windows' picker makes the file, empty, as soon as a new name is chosen. When the person
    // then chooses another place, that empty file is NeonSift's doing and is taken away again.
    // A file that was there before the picker was shown is the person's, also when it is
    // empty, and is left: only a file made since is taken for the picker's.
    private static void Forget(string path, DateTime askedUtc)
    {
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: 0 } made && KeepText.MadeByThePicker(made.CreationTimeUtc, askedUtc))
            {
                made.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It stays: an empty file, where the person pointed.
        }
    }

    private static async Task ShowAsync(XamlRoot root, KeepImportResult result)
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 380, MaxWidth = 520 };
        foreach (var line in KeepText.Result(result))
        {
            panel.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }

        var scroll = new ScrollViewer { Content = panel, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(scroll, KeepText.ResultHeading);
        var dialog = AlbumDialogs.Dialog(root, KeepText.ResultHeading, scroll, "");
        dialog.CloseButtonText = "Done";
        dialog.DefaultButton = ContentDialogButton.Close;
        await AlbumDialogs.ShowAsync(dialog);
    }
}
