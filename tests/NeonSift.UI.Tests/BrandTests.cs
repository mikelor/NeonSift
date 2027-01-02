using Bunit;
using NeonSift.UI.Components;

namespace NeonSift.UI.Tests;

/// <summary>
/// The look the style guide gives the app (sprint 14): the pulsing mark on the waiting
/// screens, and a stylesheet in which the accent and the warning are different colors.
/// </summary>
public sealed class BrandTests : UiTestContext
{
    [Fact]
    public void The_pulsing_mark_is_decoration_with_the_two_parts_the_stylesheet_moves()
    {
        var mark = Render<PulsingMark>();

        var svg = mark.Find("svg.ns-pulse-mark");
        Assert.Equal("true", svg.GetAttribute("aria-hidden"));
        Assert.Equal("", svg.TextContent.Trim());
        Assert.Single(mark.FindAll(".ns-pulse-mark-glow"));
        Assert.Equal(2, mark.FindAll(".ns-pulse-mark-prism path").Count);
    }

    [Fact]
    public void The_stylesheet_moves_nothing_unless_motion_is_welcome()
    {
        var css = Stylesheet();
        var welcome = css.IndexOf("@media (prefers-reduced-motion: no-preference)", StringComparison.Ordinal);
        Assert.True(welcome >= 0);
        var end = css.IndexOf("\n}", welcome, StringComparison.Ordinal);

        var at = -1;
        while ((at = css.IndexOf("animation:", at + 1, StringComparison.Ordinal)) >= 0)
        {
            Assert.True(at > welcome && at < end, $"An animation outside the motion block, at character {at}.");
        }
    }

    [Theory]
    [InlineData(".ns-error")]
    [InlineData(".ns-button-danger")]
    [InlineData(".ns-mark-missing")]
    [InlineData(".ns-notice-missing")]
    [InlineData(".ns-pair-problem")]
    public void What_is_wrong_or_cannot_be_undone_is_coral_not_the_accent(string selector)
        => Coral(selector);

    [Fact]
    public void The_page_a_browser_pairs_on_takes_clicks_and_shares_no_rule_with_a_photos_tile()
    {
        // ".ns-pair" is that whole page. A rule for something small given the same name once took
        // the pointer from its code field and its button, and tests that read markup did not see it.
        var css = Stylesheet();
        var rules = System.Text.RegularExpressions.Regex.Matches(css, @"[^{}]*\.ns-pair(?![\w-])[^{}]*\{[^}]*\}");

        Assert.NotEmpty(rules);
        Assert.All(rules, rule =>
        {
            Assert.DoesNotContain("pointer-events", rule.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("position: absolute", rule.Value, StringComparison.Ordinal);
        });
        Assert.Contains(".ns-both {", css, StringComparison.Ordinal);       // what a RAW and its JPEG say on their tile
    }

    private static void Coral(string selector)
    {
        var css = Stylesheet();
        var start = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(start >= 0, selector);
        var rule = css[start..css.IndexOf('}', start)];

        Assert.Contains("var(--ns-coral)", rule, StringComparison.Ordinal);
        Assert.DoesNotContain("var(--ns-neon)", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void The_accent_is_the_guides_cyan_and_the_old_red_orange_is_gone()
    {
        var css = Stylesheet();

        Assert.Contains("--ns-neon: #5fd8e8;", css, StringComparison.Ordinal);
        Assert.Contains("--ns-violet: #b07cf0;", css, StringComparison.Ordinal);
        Assert.Contains("--ns-coral: #ff6b5a;", css, StringComparison.Ordinal);
        Assert.DoesNotContain("#ff5a36", css, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Without_motion_the_mark_is_lit_and_still()
    {
        var css = Stylesheet();
        var motion = css.IndexOf("@media (prefers-reduced-motion: no-preference)", StringComparison.Ordinal);
        var rule = css.IndexOf(".ns-pulse-mark-glow { opacity: .3; }", StringComparison.Ordinal);

        // The plain rules come first and say nothing of the prism, which is then fully lit.
        Assert.True(rule >= 0 && rule < motion);
        Assert.DoesNotContain(".ns-pulse-mark-prism", css[..motion], StringComparison.Ordinal);
    }

    [Fact]
    public void The_drawings_of_the_mark_that_are_kept_in_two_places_agree()
    {
        // The pulsing mark: the brand file and the component.
        Assert.Equal(Shapes(Read("docs", "brand", "neonsift-mark-pulse.svg")), Shapes(Read("src", "NeonSift.UI", "Components", "PulsingMark.razor")));

        // The small mark's hexagon and prism are the pulsing mark's and the one-color mark's hexagon.
        var small = Shapes(Read("docs", "brand", "neonsift-mark-small.svg"));
        Assert.Equal(small, Shapes(Read("docs", "brand", "neonsift-mark-pulse.svg")).Distinct());
        Assert.Contains(small[0], Shapes(Read("docs", "brand", "neonsift-mark-mono.svg")));

        // The phone's splash is the icon's foreground on a larger canvas.
        Assert.Equal(Drawing(Read("src", "NeonSift.Maui", "Resources", "AppIcon", "appiconfg.svg")), Drawing(Read("src", "NeonSift.Maui", "Resources", "Splash", "splash.svg")));
    }

    [Fact]
    public void The_windows_manifest_has_the_version_the_build_has()
    {
        var version = System.Text.RegularExpressions.Regex.Match(Read("Directory.Build.props"), "<NeonSiftVersion>([^<]+)</NeonSiftVersion>").Groups[1].Value;
        Assert.NotEmpty(version);

        // A manifest's version always has four parts.
        var four = string.Join('.', version.Split('.').Concat(["0", "0", "0"]).Take(4));
        Assert.Contains($"<assemblyIdentity version=\"{four}\"", Read("src", "NeonSift.Windows", "app.manifest"), StringComparison.Ordinal);
    }

    /// <summary>The d of every path, in order.</summary>
    private static string[] Shapes(string svg) =>
        [.. System.Text.RegularExpressions.Regex.Matches(svg, " d=\"([^\"]+)\"").Select(m => m.Groups[1].Value)];

    /// <summary>Everything from the definitions on: what is drawn, without the canvas or the comment.</summary>
    private static string Drawing(string svg) => svg[svg.IndexOf("<defs>", StringComparison.Ordinal)..];

    private static string Stylesheet() => Read("src", "NeonSift.UI", "wwwroot", "neonsift.css");

    private static string Read(params string[] path)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "NeonSift.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return File.ReadAllText(Path.Combine([folder.FullName, .. path])).ReplaceLineEndings("\n");
    }
}
