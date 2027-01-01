namespace NeonSift.Engine.Map;

/// <summary>Once at start-up, off the start-up path, whether or not anybody opens the map: see <see cref="MapTiles.CleanUp"/>.</summary>
internal sealed class MapTilesCleanUp(MapTiles tiles) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(tiles.CleanUp, stoppingToken);
}
