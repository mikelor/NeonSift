using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class MapTileAddressTests
{
    [Fact]
    public void A_place_on_the_map_is_read()
    {
        Assert.True(MapTileAddress.TryRead("12/655/1430", out var tile));
        Assert.Equal((12, 655, 1430), tile);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1/0")]
    [InlineData("1/0/0/0")]
    [InlineData("1/2/0")]
    [InlineData("1/0/-1")]
    [InlineData("1/0/+1")]
    [InlineData("1/0/ 1")]
    [InlineData("23/0/0")]
    [InlineData("1/0/0?x=1")]
    [InlineData("1/0/../../roots")]
    [InlineData("99999999999/0/0")]
    public void Anything_else_is_not(string address) => Assert.False(MapTileAddress.TryRead(address, out _));

    [Fact]
    public void A_page_gets_the_pictures_from_the_engine_or_from_what_stands_before_it()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost:5310") };

        Assert.Equal("http://localhost:5310/api/v1/map/tiles/{z}/{x}/{y}", new NeonSiftHttpClient(http).GetMapTileUrls());
        Assert.Equal("map/tiles/{z}/{x}/{y}", new NeonSiftHttpClient(http, mapTileBase: "map/tiles/").GetMapTileUrls());
    }
}
