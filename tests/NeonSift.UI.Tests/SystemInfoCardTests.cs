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
    public void Asks_again_until_the_engine_knows_what_it_runs_on()
    {
        var asked = 0;
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(new SystemInfo(
            "1.2.3", "Windows 11", "Arm64", ".NET 11", true, ++asked < 3 ? SystemInfo.BackendStarting : "qnn-htp", ["jpeg"], DateTimeOffset.UtcNow))));

        var card = Render<SystemInfoCard>(parameters => parameters.Add(p => p.AskAgainAfter, TimeSpan.FromMilliseconds(5)));

        card.WaitForAssertion(() => Assert.Contains("Snapdragon NPU (qnn-htp)", card.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Assert.Equal(3, asked);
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

        // Nothing downloads the model, so the page says where the steps are.
        var help = card.Find(".ns-model-help a");
        Assert.Equal("How to add the search model", help.TextContent);
        Assert.EndsWith("docs/USER_GUIDE.md#search-and-the-search-model", help.GetAttribute("href"), StringComparison.Ordinal);
    }

    [Fact]
    public void Says_nothing_about_adding_a_model_when_the_model_is_in_use()
    {
        var info = new SystemInfo(
            "1.2.3", "Windows 11", "Arm64", ".NET 11", true, "cpu", ["jpeg"], DateTimeOffset.UtcNow,
            Model: "siglip2-base-patch16-224 (qaihub-float-1)");
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(info)));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() => Assert.Contains("siglip2-base-patch16-224", card.Markup, StringComparison.Ordinal));
        Assert.Empty(card.FindAll(".ns-model-help"));
    }

    [Fact]
    public void Says_when_photos_are_embedded_but_the_text_half_of_the_model_is_missing()
    {
        var info = new SystemInfo(
            "1.2.3", "Windows 11", "Arm64", ".NET 11", true, "cpu", ["jpeg"], DateTimeOffset.UtcNow,
            Model: "siglip2-base-patch16-224 (qaihub-float-1)",
            SearchProblem: "The model siglip2-base-patch16-224 is not installed: text_encoder.onnx is missing from the models folder.");
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(info)));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() =>
        {
            Assert.Contains("search itself will not work.", card.Markup, StringComparison.Ordinal);
            Assert.Contains("text_encoder.onnx is missing", card.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Photos are not being made searchable.", card.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Names_the_backend_in_words_and_says_why_a_better_one_is_not_in_use()
    {
        var info = new SystemInfo(
            "1.2.3", "Windows 11", "Arm64", ".NET 11", true, "cpu", ["jpeg"], DateTimeOffset.UtcNow,
            BackendNote: "qnn-htp: ONNX Runtime found no NPU through the QNN provider.");
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(info)));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() =>
        {
            Assert.Contains("CPU (cpu)", card.Markup, StringComparison.Ordinal);
            Assert.Contains("Not in use: qnn-htp: ONNX Runtime found no NPU", card.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Says_why_photos_are_being_made_searchable_again()
    {
        var info = new SystemInfo(
            "1.2.3", "Windows 11", "Arm64", ".NET 11", true, "cpu", ["jpeg"], DateTimeOffset.UtcNow,
            ModelNote: "The search model has changed, so 12 photos are still to be made searchable again.");
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(info)));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() => Assert.Contains("The search model has changed", card.Find(".ns-model-note").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void The_npu_in_use_needs_no_note()
    {
        var info = new SystemInfo("1.2.3", "Windows 11", "Arm64", ".NET 11", true, "qnn-htp", ["jpeg"], DateTimeOffset.UtcNow);
        Services.AddSingleton<INeonSiftClient>(new StubClient(() => Task.FromResult(info)));

        var card = Render<SystemInfoCard>();

        card.WaitForAssertion(() => Assert.Contains("Snapdragon NPU (qnn-htp)", card.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Not in use", card.Markup, StringComparison.Ordinal);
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
