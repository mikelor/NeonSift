#if DEBUG
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using NeonSift.WindowsApp.Services;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace NeonSift.WindowsApp;

/// <summary>
/// For trying the app without a person at it, in debug builds only; none of this is in the
/// app that is published. With NEONSIFT_DEBUG_HOOKS set to a folder, the window does what
/// the lines of want.txt in that folder say and then removes the file:
/// "snap name" saves its own picture as name.png (a locked screen shows nothing to a
/// screenshot), "all" selects every photo, "tick 5" selects or unselects the sixth, "to 250"
/// selects from the one last ticked to the 251st as Shift with a click does, and "show 400"
/// scrolls the 401st into view.
/// With NEONSIFT_DEBUG_FAIL_EVERY set to n, every nth page or picture fails, to see that the
/// grid recovers.
/// </summary>
internal static class DebugHooks
{
    // Held here: a timer nothing holds is collected, and the hooks then stop without a word.
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? s_timer;

    public static void Start(Window window, Func<LibraryPage?> library)
    {
        if (Environment.GetEnvironmentVariable("NEONSIFT_DEBUG_HOOKS") is not { Length: > 0 } folder)
        {
            return;
        }

        var want = Path.Combine(folder, "want.txt");
        var busy = false;
        var timer = s_timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += async (_, _) =>
        {
            if (busy || !File.Exists(want))
            {
                return;
            }

            busy = true;
            try
            {
                foreach (var line in await File.ReadAllLinesAsync(want))
                {
                    switch (line.Split(' ', 2))
                    {
                        case ["snap", var name]:
                            await SnapAsync(window, Path.Combine(folder, name + ".png"));
                            break;
                        case ["all"] when library() is { } page:
                            page.Selection.All(page.Grid.ItemsSource is PhotoList list ? list.Count : 0);
                            break;
                        case ["tick", var index] when library() is { } page:
                            page.ToggleAt(int.Parse(index, System.Globalization.CultureInfo.InvariantCulture));
                            break;
                        case ["to", var index] when library() is { } page:
                            await page.ExtendToAsync(int.Parse(index, System.Globalization.CultureInfo.InvariantCulture));
                            break;
                        case ["show", var index] when library() is { } page:
                            page.Bring(int.Parse(index, System.Globalization.CultureInfo.InvariantCulture));
                            break;
                        case ["open", var index] when library() is { } page:
                            page.Open(int.Parse(index, System.Globalization.CultureInfo.InvariantCulture));
                            break;
                        case ["wait", var ms]:
                            await Task.Delay(int.Parse(ms, System.Globalization.CultureInfo.InvariantCulture));
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "error.txt"), ex.ToString());
            }
            finally
            {
                File.Delete(want);
                busy = false;
            }
        };
        timer.Start();
    }

    private static async Task SnapAsync(Window window, string to)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(window.Content);
        var pixels = await bitmap.GetPixelsAsync();
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        await File.WriteAllBytesAsync(to, bytes);
    }

    /// <summary>Makes every nth request for a page or a picture fail, when asked to.</summary>
    public static HttpMessageHandler Failing(HttpMessageHandler inner) =>
        int.TryParse(Environment.GetEnvironmentVariable("NEONSIFT_DEBUG_FAIL_EVERY"), out var every) && every > 0
            ? new FailingHandler(every) { InnerHandler = inner }
            : inner;

    private sealed class FailingHandler(int every) : DelegatingHandler
    {
        private int _asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Not the first page: without that there is no grid to look at.
            var path = request.RequestUri!.PathAndQuery;
            var counts = path.Contains("/thumbs/", StringComparison.Ordinal) || (path.Contains("skip=", StringComparison.Ordinal) && !path.Contains("skip=0&", StringComparison.Ordinal));
            return counts && Interlocked.Increment(ref _asked) % every == 0
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Failed on purpose."))
                : base.SendAsync(request, cancellationToken);
        }
    }
}
#endif
