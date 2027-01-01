using System.Collections.Concurrent;
using System.Net;

namespace NeonSift.Engine.Tests.Support;

/// <summary>OpenStreetMap's tile server, played from memory. It notes every request and how many were under way at once.</summary>
internal sealed class FakeTileServer : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private int _running;

    public sealed record Asked(string Address, string UserAgent, string? IfNoneMatch, string[] Headers);

    public ConcurrentQueue<Asked> Requests { get; } = new();

    public int MostAtOnce { get; private set; }

    /// <summary>What it answers; left alone, a small picture with no word on how long to keep it.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = static _ => Picture();

    /// <summary>When set, no answer comes before this does.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public static byte[] PictureBytes(int size = 64, byte fill = 7)
    {
        var bytes = new byte[size];
        Array.Fill(bytes, fill);
        ((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]).CopyTo(bytes);
        return bytes;
    }

    public static HttpResponseMessage Picture(byte[]? bytes = null) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes ?? PictureBytes()) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            MostAtOnce = Math.Max(MostAtOnce, ++_running);
        }

        Requests.Enqueue(new Asked(
            request.RequestUri!.AbsoluteUri,
            request.Headers.UserAgent.ToString(),
            request.Headers.IfNoneMatch.Count == 0 ? null : request.Headers.IfNoneMatch.ToString(),
            [.. request.Headers.Select(header => header.Key).Order(StringComparer.Ordinal)]));
        try
        {
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }

            return Answer(request);
        }
        finally
        {
            lock (_gate)
            {
                _running--;
            }
        }
    }
}
