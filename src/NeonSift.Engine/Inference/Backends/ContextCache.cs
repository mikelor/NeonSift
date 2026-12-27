using System.Security.Cryptography;
using System.Text;

namespace NeonSift.Engine.Inference.Backends;

/// <summary>
/// Keeps what an accelerator made of a model, so the seconds it takes to compile an encoder
/// are spent once and not at every start. It knows folders and names only: what is in a
/// compiled model, and how one is made or loaded, is the backend's business.
/// <para>
/// Layout: <c>{root}/{key}/{encoder}/context.onnx</c> and whatever the provider writes beside
/// it. A compiled model is written into a folder of its own and given its final name only
/// when complete, so a write cut short is never mistaken for a cache.
/// </para>
/// </summary>
internal sealed partial class ContextCache(string root, ILogger logger)
{
    public const string FileName = "context.onnx";
    private const string BuildingMark = ".building-";

    public string Root { get; } = root;

    /// <summary>
    /// A folder name that changes whenever a compiled model would no longer fit: another
    /// model or version, other encoder files, another provider or runtime version, another
    /// chip. Readable at the front, exact at the back.
    /// </summary>
    /// <param name="runtime">
    /// Everything else a compiled model depends on: the provider, the machine, and what the
    /// manifest does not say about the files (it gives their sizes, not their contents).
    /// </param>
    public static string Key(ModelManifest model, BackendFiles files, string runtime)
    {
        var text = new StringBuilder()
            .Append(model.Id).Append('\n').Append(model.Version).Append('\n').Append(model.Dimensions).Append('\n').Append(runtime).Append('\n');
        foreach (var file in files.ImageEncoder.Concat(files.TextEncoder))
        {
            text.Append(file.Path.Replace('\\', '/')).Append(':').Append(file.Bytes).Append('\n');
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())).AsSpan(0, 8));
        var name = new string([.. model.Id.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(40)]);
        return name.Length > 0 ? $"{name}-{hash}" : hash;
    }

    /// <summary>
    /// The encoder from the cache when there is one that loads, otherwise compiled now and
    /// kept for next time. A cache that will not load is thrown away and made again: it is
    /// never a reason to give up on the backend.
    /// </summary>
    /// <param name="fromCache">Loads the compiled model at the path given.</param>
    /// <param name="compile">Compiles the model, writing the compiled form to the path given, and returns it loaded.</param>
    /// <param name="isLoadFailure">Which exceptions from <paramref name="fromCache"/> mean "this cache is no good".</param>
    public T Load<T>(string key, string encoder, Func<string, T> fromCache, Func<string, T> compile, Func<Exception, bool> isLoadFailure)
    {
        var kept = Path.Combine(Root, key, encoder);
        var keptFile = Path.Combine(kept, FileName);

        if (File.Exists(keptFile))
        {
            try
            {
                var loaded = fromCache(keptFile);
                LogFromCache(encoder, kept);
                return loaded;
            }
            catch (Exception ex) when (isLoadFailure(ex))
            {
                LogUnusable(ex, encoder, kept);
            }
        }

        // Nothing kept, half a cache (no context file), or one the provider refused.
        TryDelete(kept);

        var building = Path.Combine(Root, key, encoder + BuildingMark + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(building);
        T compiled;
        try
        {
            compiled = compile(Path.Combine(building, FileName));
        }
        catch
        {
            TryDelete(building);
            throw;
        }

        try
        {
            if (!File.Exists(Path.Combine(building, FileName)))
            {
                // The provider compiled without writing anything. It works; it just starts slowly every time.
                LogNothingWritten(encoder);
                TryDelete(building);
            }
            else
            {
                Directory.Move(building, kept);
                LogCompiled(encoder, kept);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The model is loaded and usable; only the keeping failed. The folder is swept up at a later start.
            LogNotKept(ex, encoder, building);
        }

        return compiled;
    }

    /// <summary>
    /// Removes what no longer belongs to <paramref name="keepKey"/>: compiled models of other
    /// model or provider versions (hundreds of megabytes each), and folders a stopped engine
    /// left half written.
    /// </summary>
    public void Prune(string keepKey)
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        try
        {
            foreach (var folder in Directory.EnumerateDirectories(Root))
            {
                if (!string.Equals(Path.GetFileName(folder), keepKey, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(folder);
                    continue;
                }

                foreach (var left in Directory.EnumerateDirectories(folder, "*" + BuildingMark + "*"))
                {
                    TryDelete(left);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNotPruned(ex, Root);
        }
    }

    private void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNotPruned(ex, folder);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Encoder} encoder was loaded from its compiled form in {Folder}")]
    private partial void LogFromCache(string encoder, string folder);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Encoder} encoder was compiled for this machine and kept in {Folder}")]
    private partial void LogCompiled(string encoder, string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The compiled {Encoder} encoder in {Folder} could not be loaded; it is compiled again")]
    private partial void LogUnusable(Exception exception, string encoder, string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Encoder} encoder was compiled but nothing was written to keep; it will be compiled again at the next start")]
    private partial void LogNothingWritten(string encoder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The compiled {Encoder} encoder could not be kept (left in {Folder}); it will be compiled again at the next start")]
    private partial void LogNotKept(Exception exception, string encoder, string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A folder of compiled models could not be removed: {Folder}")]
    private partial void LogNotPruned(Exception exception, string folder);
}
