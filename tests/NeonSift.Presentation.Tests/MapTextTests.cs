using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class MapTextTests
{
    private static MapSetup Map(bool isOn = true, string? problem = null, bool own = false) => new(isOn, own ? "tiles.example.com" : "tile.openstreetmap.org", own, "credit", "https://example.com", 19, problem);

    [Theory]
    [InlineData("OpenStreetMap")]
    [InlineData("internet address")]
    [InlineData("the name NeonSift with a link to its project page")]
    [InlineData("which parts of the map")]
    public void What_is_sent_and_to_whom_is_said_before_the_yes(string said) =>
        Assert.Contains(said, MapText.WhatIsSent(Map(isOn: false)), StringComparison.Ordinal);

    [Fact]
    public void A_server_the_person_chose_is_the_one_they_are_asked_about()
    {
        var asked = MapText.WhatIsSent(Map(isOn: false, own: true));
        Assert.Contains("tiles.example.com", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenStreetMap", asked, StringComparison.Ordinal);
        Assert.Contains("tiles.example.com", MapText.Trouble(Map(problem: MapProblem.Refused, own: true)), StringComparison.Ordinal);
    }

    [Fact]
    public void Trouble_is_named_only_while_the_map_is_on()
    {
        Assert.Null(MapText.Trouble(Map()));
        Assert.Null(MapText.Trouble(Map(isOn: false, MapProblem.Refused)));
        Assert.Contains("not giving them out", MapText.Trouble(Map(problem: MapProblem.Refused)), StringComparison.Ordinal);
        Assert.Contains("no answer from OpenStreetMap", MapText.Trouble(Map(problem: MapProblem.Unreachable)), StringComparison.Ordinal);
        Assert.NotNull(MapText.Trouble(Map(problem: "something newer than this app")));
    }
}
