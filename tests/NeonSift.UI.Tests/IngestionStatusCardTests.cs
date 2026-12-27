using System.Threading.Channels;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;

namespace NeonSift.UI.Tests;

public sealed class IngestionStatusCardTests : BunitContext
{
    [Fact]
    public void Shows_each_status_as_it_arrives()
    {
        var engine = new StreamingClient();
        Services.AddSingleton<INeonSiftClient>(engine);

        var card = Render<IngestionStatusCard>();
        Assert.Contains("Waiting for the engine", card.Markup, StringComparison.Ordinal);

        engine.Send(new Scanning("Holiday", 1234));
        card.WaitForAssertion(() =>
        {
            Assert.Contains("Scanning Holiday", card.Markup, StringComparison.Ordinal);
            Assert.Contains(1234.ToString("N0"), card.Markup, StringComparison.Ordinal);
        });

        engine.Send(new Processing(Hashed: 900, Thumbnailed: 0, Embedded: 0, Remaining: 334, AssetsPerSecond: 512.5, Backend: "none"));
        card.WaitForAssertion(() =>
        {
            Assert.Contains("Processing", card.Markup, StringComparison.Ordinal);
            Assert.Contains("334", card.Markup, StringComparison.Ordinal);
        });

        engine.Send(new Idle(Assets: 1234, Browsable: 0, Searchable: 0));
        card.WaitForAssertion(() =>
        {
            Assert.Contains("Up to date", card.Markup, StringComparison.Ordinal);
            Assert.Contains("ns-status-ok", card.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Shows_a_fault_as_an_error()
    {
        var engine = new StreamingClient();
        Services.AddSingleton<INeonSiftClient>(engine);
        var card = Render<IngestionStatusCard>();

        engine.Send(new Faulted("ingestion", "SqliteException"));

        card.WaitForAssertion(() =>
        {
            Assert.Contains("Stopped in ingestion: SqliteException", card.Markup, StringComparison.Ordinal);
            Assert.Contains("ns-status-error", card.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Stops_watching_when_it_is_removed()
    {
        var engine = new StreamingClient();
        Services.AddSingleton<INeonSiftClient>(engine);
        Render<IngestionStatusCard>();

        await DisposeAsync();

        Assert.True(engine.Cancelled);
    }

    private sealed class StreamingClient : FakeNeonSiftClient
    {
        private readonly Channel<IngestionStatus> _statuses = Channel.CreateUnbounded<IngestionStatus>();

        public bool Cancelled { get; private set; }

        public void Send(IngestionStatus status) => _statuses.Writer.TryWrite(status);

        public override async IAsyncEnumerable<IngestionStatus> WatchIngestionAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            using var registration = cancellationToken.Register(() => Cancelled = true);
            await foreach (var status in _statuses.Reader.ReadAllAsync(cancellationToken))
            {
                yield return status;
            }
        }
    }
}
