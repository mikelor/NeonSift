using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using NeonSift.Engine.Inference.Fetch;

namespace NeonSift.Engine.Tests.Support;

/// <summary>
/// The servers a model is downloaded from, played from memory, so no test reaches the
/// internet. It records every request, answers range requests as a real server does, and
/// can be told to misbehave.
/// </summary>
internal sealed class FakeModelHost : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly List<Asked> _requests = [];

    /// <summary>What is served, by address. An address that is not here answers 404.</summary>
    public Dictionary<Uri, byte[]> Files { get; } = [];

    /// <summary>Every request so far.</summary>
    public IReadOnlyList<Asked> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>Answer everything with this status and no file.</summary>
    public HttpStatusCode? Refuse { get; set; }

    /// <summary>Fail every request as a machine with no connection does.</summary>
    public bool Offline { get; set; }

    /// <summary>Answer a range request with the whole file, as a server without range support does.</summary>
    public bool IgnoreRange { get; set; }

    /// <summary>Close the connection after this many bytes of a body. One time only.</summary>
    public int? CloseAfter { get; set; }

    /// <summary>After this many bytes of a body, wait for <see cref="Release"/> (or for ever) before sending the rest.</summary>
    public int? PauseAfter { get; set; }

    /// <summary>Lets a paused body carry on; left alone, it never does.</summary>
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when a body has reached its pause.</summary>
    public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var from = request.Headers.Range?.Ranges.Single().From;
        lock (_gate)
        {
            _requests.Add(new Asked(request.RequestUri!, from, [.. request.Headers.Select(header => header.Key)], request.Headers.UserAgent.ToString()));
        }

        if (Offline)
        {
            throw new HttpRequestException("No such host is known.");
        }

        if (Refuse is { } status)
        {
            return Task.FromResult(new HttpResponseMessage(status) { ReasonPhrase = "Refused", Content = new ByteArrayContent([]) });
        }

        if (!Files.TryGetValue(request.RequestUri!, out var file))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = "Not Found", Content = new ByteArrayContent([]) });
        }

        var start = from is { } asked && !IgnoreRange ? (int)asked : 0;
        var end = file.Length;
        if (CloseAfter is { } close)
        {
            end = Math.Min(end, start + close);
            CloseAfter = null;
        }

        var response = new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new StreamContent(new Body(this, file, start, end, PauseAfter is { } pause ? start + pause : null)),
        };
        response.Content.Headers.ContentLength = file.Length - start;
        if (start > 0)
        {
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, file.Length - 1, file.Length);
        }

        return Task.FromResult(response);
    }

    /// <summary>One request: where to, from which byte when it asked to carry on, and the names of its headers.</summary>
    internal sealed record Asked(Uri Url, long? From, IReadOnlyList<string> Headers, string UserAgent);

    private sealed class Body(FakeModelHost host, byte[] file, int start, int end, int? pauseAt) : Stream
    {
        private int _at = start;
        private bool _paused;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (pauseAt is { } pause && _at >= pause && !_paused)
            {
                _paused = true;
                host.Paused.TrySetResult();
                await host.Release.Task.WaitAsync(cancellationToken);
            }

            var limit = pauseAt is { } stop && !_paused ? Math.Min(end, stop) : end;
            var count = Math.Min(Math.Min(buffer.Length, 3), limit - _at);      // a few bytes at a time, as a network does
            file.AsSpan(_at, count).CopyTo(buffer.Span);
            _at += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// A model small enough to download in a test: the three files <see cref="FakeModel"/>'s
/// manifest names, two of them in a zip on one server and the third alone on another.
/// </summary>
internal static class TinyModel
{
    public static readonly Uri Archive = new("https://models.example/pack/tiny-model.zip");
    public static readonly Uri Tokenizer = new("https://files.example/tiny/tokenizer.bin");

    public static readonly byte[] Image = [1, 2, 3];
    public static readonly byte[] Text = [4, 5, 6, 7, 8];
    public static readonly byte[] TokenizerFile = [9, 10, 11, 12, 13, 14, 15];

    /// <summary>The zip as the server has it, with one entry more than is wanted.</summary>
    public static byte[] Zip(byte[]? image = null, byte[]? text = null)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "pack/notes.json", "{}"u8.ToArray());
            Add(zip, "pack/image/image.bin", image ?? Image);
            Add(zip, "pack/text/text.bin", text ?? Text);
        }

        return buffer.ToArray();
    }

    public static ModelSource Source() => new(
        FakeModel.Id,
        "1",
        new ModelArchive(Archive, Zip().Length,
        [
            new("pack/image/image.bin", "image.bin", Image.Length, Hash(Image)),
            new("pack/text/text.bin", "text.bin", Text.Length, Hash(Text)),
        ]),
        [new(Tokenizer, "tokenizer.bin", TokenizerFile.Length, Hash(TokenizerFile))]);

    /// <summary>A host that serves the model as <see cref="Source"/> describes it.</summary>
    public static FakeModelHost Host() => new() { Files = { [Archive] = Zip(), [Tokenizer] = TokenizerFile } };

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        entry.Write(bytes);
    }
}
