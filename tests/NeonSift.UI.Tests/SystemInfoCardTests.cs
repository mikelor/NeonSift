using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;

namespace NeonSift.UI.Tests;

public sealed class SystemInfoCardTests : BunitContext
{
    [Fact]
    public void Shows_engine_details_when_the_engine_answers()
    {
        var info = new SystemInfo("1.2.3", "Windows 11", "Arm64", ".NET 11", true, "none", ["jpeg", "png"], DateTimeOffset.UtcNow);
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(info)));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() =>
        {
            Assert.Contains("Connected", card.Markup, StringComparison.Ordinal);
            Assert.Contains("1.2.3", card.Markup, StringComparison.Ordinal);
            Assert.Contains("Native AOT", card.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("not being made searchable", card.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Names_the_search_model_and_says_why_when_photos_cannot_be_made_searchable()
    {
        var info = new SystemInfo(
            "1.2.3", "Windows 11", "Arm64", ".NET 11", true, "none", ["jpeg"], DateTimeOffset.UtcNow,
            Model: "siglip2-base-patch16-224 (qaihub-float-1)",
            ModelProblem: "The model siglip2-base-patch16-224 is not installed: image_encoder.onnx is missing from the models folder.");
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(info)));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() =>
        {
            Assert.Contains("siglip2-base-patch16-224 (qaihub-float-1)", card.Markup, StringComparison.Ordinal);
            Assert.Contains("Photos are not being made searchable.", card.Markup, StringComparison.Ordinal);
            Assert.Contains("image_encoder.onnx is missing", card.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Shows_an_error_when_the_engine_is_unreachable()
    {
        Services.AddSingleton<INeonSiftClient>(
            new StubClient(() => Task.FromException<SystemInfo>(new HttpRequestException("connection refused"))));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() =>
            Assert.Contains("Engine unreachable: connection refused", card.Markup, StringComparison.Ordinal));
    }

    private sealed class StubClient(Func<Task<SystemInfo>> result) : FakeNeonSiftClient
    {
        public override Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) => result();
    }
}
