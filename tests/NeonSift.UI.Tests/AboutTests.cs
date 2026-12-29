using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;
using NeonSift.UI.Pages;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

/// <summary>The About page, and the licence inventory it reads from inside the build (sprint 15).</summary>
public sealed class AboutTests : BunitContext
{
    private static readonly LicenceInventory s_inventory = LicenceInventory.Current;

    private Calls Use(ModelSetup? model = null, NpuSetup? npu = null)
    {
        var client = new Calls(model, npu);
        Services.AddSingleton<INeonSiftClient>(client);
        return client;
    }

    private IRenderedComponent<About> Page(bool onEngineMachine = true) =>
        Render<About>(parameters => parameters.AddCascadingValue(new HostContext(IsOnEngineMachine: onEngineMachine)));

    private static PackageLicence AWindowsPackage => s_inventory.Packages.First(p => p.Windows && p.Licence == "MIT");

    [Fact]
    public void The_inventory_in_the_build_names_a_licence_and_holds_its_text_for_every_package()
    {
        Assert.NotEmpty(s_inventory.Packages);
        Assert.NotEmpty(s_inventory.BuildOnly);
        Assert.All(s_inventory.Packages, package =>
        {
            Assert.False(string.IsNullOrWhiteSpace(package.Licence), package.Id);
            Assert.False(string.IsNullOrWhiteSpace(s_inventory.TextOf(package.Text)), package.Id);
            Assert.True(package.Windows || package.Android, package.Id);
        });
        Assert.All(s_inventory.Carried, carried => Assert.False(string.IsNullOrWhiteSpace(s_inventory.TextOf(carried.Text)), carried.Name));
    }

    [Fact]
    public void Nothing_of_qualcomms_is_in_the_inventory_of_what_is_shipped()
    {
        Assert.DoesNotContain(s_inventory.Packages, p => p.Id.Contains("QNN", StringComparison.OrdinalIgnoreCase) || p.Id.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_page_says_what_neonsift_is_its_version_and_what_stays_on_the_computer()
    {
        Use();

        var page = Page();

        Assert.Contains("NeonSift: Local Photo Library", page.Find("h1").TextContent);
        Assert.Contains($"Version {LicenceInventory.Version}", page.Markup);
        Assert.Matches(@"^\d+\.\d+\.\d+", LicenceInventory.Version);
        Assert.Contains("stay on your own computer", page.Markup);
        Assert.Equal(
            [About.Repository, About.Guide, About.Issues],
            page.FindAll(".ns-about-links a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Neonsifts_own_licence_is_read_from_the_page()
    {
        Use();
        var page = Page();
        Assert.DoesNotContain("Permission is hereby granted", page.Markup);

        page.Find("#ns-about-own ~ .ns-licence-text button").Click();

        Assert.Contains("MIT License", page.Markup);
        Assert.Contains("Permission is hereby granted", page.Markup);
    }

    [Fact]
    public void The_artwork_is_said_to_be_under_its_own_licence_and_not_the_codes()
    {
        Use();

        var page = Page();

        var link = page.Find($"a[href='{About.ArtworkLicence}']");
        Assert.Equal("Creative Commons Attribution-NonCommercial 4.0", link.TextContent);
        Assert.Equal("noopener", link.GetAttribute("rel"));
        Assert.Contains("licensed apart from the code", page.Markup);
        Assert.Contains("not for commercial use", page.Markup);
    }

    [Fact]
    public void Every_shipped_package_is_listed_with_its_version_publisher_and_licence_and_no_text_until_asked()
    {
        Use();

        var page = Page();

        var rows = page.FindAll("button.ns-licence-row");
        Assert.Equal(s_inventory.Packages.Count + s_inventory.Carried.Count, rows.Count);
        var row = rows.First(r => r.TextContent.Contains(AWindowsPackage.Id + " " + AWindowsPackage.Version));
        Assert.Contains(AWindowsPackage.Licence, row.TextContent);
        Assert.Contains(AWindowsPackage.Publisher!, row.TextContent);
        Assert.Empty(page.FindAll("pre"));
    }

    [Fact]
    public void Choosing_a_package_shows_its_licence_and_choosing_another_closes_the_first()
    {
        Use();
        var page = Page();
        var first = AWindowsPackage;
        var second = s_inventory.Packages.First(p => p.Id != first.Id && p.Notices is null);

        Row(page, first.Id).Click();

        var shown = Assert.Single(page.FindAll("pre"));
        Assert.Equal(s_inventory.TextOf(first.Text), shown.TextContent);
        Assert.Equal("true", Row(page, first.Id).GetAttribute("aria-expanded"));

        Row(page, second.Id).Click();

        Assert.Equal(s_inventory.TextOf(second.Text), Assert.Single(page.FindAll("pre")).TextContent);
        Assert.Equal("false", Row(page, first.Id).GetAttribute("aria-expanded"));

        Row(page, second.Id).Click();

        Assert.Empty(page.FindAll("pre"));
    }

    [Fact]
    public void A_package_with_notices_of_its_own_offers_them_apart_from_its_licence()
    {
        Use();
        var page = Page();
        var package = s_inventory.Packages.First(p => p.Notices is not null);

        Row(page, package.Id).Click();
        Assert.Single(page.FindAll("pre"));

        page.FindAll(".ns-licence-text button").First(b => b.TextContent.Contains("is itself built from")).Click();

        Assert.Contains(page.FindAll("pre"), pre => pre.TextContent == s_inventory.TextOf(package.Notices));
    }

    [Fact]
    public void What_is_carried_inside_a_package_is_named_with_what_carries_it()
    {
        Use();
        var page = Page();
        var carried = s_inventory.Carried.First(c => c.Name == "ONNX Runtime");

        var row = Row(page, carried.Name);
        Assert.Contains(carried.CarriedBy!, row.TextContent);
        row.Click();

        Assert.Equal(s_inventory.TextOf(carried.Text), Assert.Single(page.FindAll("pre")).TextContent);
    }

    [Fact]
    public void The_find_box_narrows_every_list()
    {
        Use();
        var page = Page();

        page.Find("#ns-about-find").Input("sqlite");

        var rows = page.FindAll("button.ns-licence-row");
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Contains("sqlite", row.TextContent, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void What_only_builds_and_tests_neonsift_is_listed_apart_and_only_when_asked()
    {
        Use();
        var page = Page();
        Assert.Empty(page.FindAll(".ns-licences-plain li"));

        page.FindAll("button").First(b => b.TextContent.Contains($"Show all {s_inventory.BuildOnly.Count}")).Click();

        Assert.Equal(s_inventory.BuildOnly.Count, page.FindAll(".ns-licences-plain li").Count);
        Assert.Contains("None of these is part of what is installed", page.Markup);
    }

    [Fact]
    public void The_computer_itself_is_told_where_the_model_and_the_npus_software_stand()
    {
        var accepted = new DateTimeOffset(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);
        Use(ModelSetupCardTests.A(ModelSetupState.Installed), new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: accepted));

        var page = Page();

        page.WaitForAssertion(() => Assert.Contains("It is on this computer.", page.Markup));
        Assert.Contains($"You agreed to use it under that licence on {accepted.ToLocalTime():d}.", page.Markup);
        Assert.Contains("Apache License 2.0", page.Markup);
        Assert.Contains("not open source", page.Markup);
    }

    [Fact]
    public void A_computer_with_neither_says_so()
    {
        Use(ModelSetupCardTests.A(ModelSetupState.Offered), new NpuSetup(NpuSetupState.Offered));

        var page = Page();

        page.WaitForAssertion(() => Assert.Contains("It is not on this computer.", page.Markup));
        Assert.Contains("It has not been set up on this computer.", page.Markup);
    }

    [Fact]
    public void A_paired_device_is_shown_the_whole_page_and_asks_the_engine_nothing()
    {
        var client = Use();

        var page = Page(onEngineMachine: false);

        Assert.Equal(0, client.Count);
        Assert.Contains("The search model", page.Markup);
        Assert.NotEmpty(page.FindAll("button.ns-licence-row"));
        Assert.DoesNotContain("on this computer.", page.Markup);
    }

    [Fact]
    public void An_engine_that_does_not_answer_costs_the_page_nothing()
    {
        Use().Fail = true;

        var page = Page();

        Assert.Contains("What NeonSift is built from", page.Markup);
        Assert.NotEmpty(page.FindAll("button.ns-licence-row"));
    }

    private static AngleSharp.Dom.IElement Row(IRenderedComponent<About> page, string name) =>
        page.FindAll("button.ns-licence-row").First(r => r.QuerySelector(".ns-licence-name")!.TextContent.StartsWith(name + " ", StringComparison.Ordinal));

    private sealed class Calls(ModelSetup? model, NpuSetup? npu) : FakeNeonSiftClient
    {
        public int Count { get; private set; }

        public bool Fail { get; set; }

        public override Task<ModelSetup> GetModelSetupAsync(CancellationToken cancellationToken = default)
        {
            Count++;
            return Fail ? throw new HttpRequestException("The engine is not answering.") : Task.FromResult(model ?? ModelSetupCardTests.A(ModelSetupState.Installed));
        }

        public override Task<NpuSetup> GetNpuSetupAsync(CancellationToken cancellationToken = default)
        {
            Count++;
            return Fail ? throw new HttpRequestException("The engine is not answering.") : Task.FromResult(npu ?? new NpuSetup(NpuSetupState.Unavailable));
        }
    }
}
