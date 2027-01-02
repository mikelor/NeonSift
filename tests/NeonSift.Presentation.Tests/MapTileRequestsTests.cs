namespace NeonSift.Presentation.Tests;

public sealed class MapTileRequestsTests
{
    private readonly MapTileRequests _tiles = new();
    private int _asked;

    private async Task<int> WaitAsync(CancellationToken leaving)
    {
        _asked++;
        await Task.Delay(Timeout.Infinite, leaving);
        return 0;
    }

    [Fact]
    public async Task One_that_is_left_ends_and_the_others_go_on()
    {
        var left = _tiles.RunAsync(1, WaitAsync);
        var wanted = _tiles.RunAsync(2, WaitAsync);

        _tiles.Leave([1]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        Assert.False(wanted.IsCompleted);
        _tiles.LeaveAll();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wanted);
    }

    [Fact]
    public async Task One_that_was_left_before_it_came_is_never_asked_for()
    {
        _tiles.Leave([7]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _tiles.RunAsync(7, WaitAsync));

        Assert.Equal(0, _asked);
    }

    [Fact]
    public async Task One_that_came_is_handed_over_and_the_same_number_can_be_used_to_try_again()
    {
        Assert.Equal(3, await _tiles.RunAsync(3, _ => Task.FromResult(3)));
        Assert.Equal(4, await _tiles.RunAsync(3, _ => Task.FromResult(4)));
    }

    [Fact]
    public async Task The_numbers_of_a_page_that_is_gone_are_free_for_the_next()
    {
        _tiles.Leave([1]);
        _tiles.LeaveAll();

        Assert.Equal(5, await _tiles.RunAsync(1, _ => Task.FromResult(5)));
    }
}
