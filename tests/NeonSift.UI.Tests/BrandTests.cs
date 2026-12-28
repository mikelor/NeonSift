using Bunit;
using NeonSift.UI.Components;

namespace NeonSift.UI.Tests;

/// <summary>
/// The look the style guide gives the app (sprint 14): the pulsing mark on the waiting
/// screens, and a stylesheet in which the accent and the warning are different colours.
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

    private static string Stylesheet()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "NeonSift.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return File.ReadAllText(Path.Combine(folder.FullName, "src", "NeonSift.UI", "wwwroot", "neonsift.css")).ReplaceLineEndings("\n");
    }
}
