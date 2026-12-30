namespace NeonSift.Presentation.Tests;

public sealed class LatestTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void A_newer_turn_ends_the_one_before_and_only_the_newest_may_show_its_answer()
    {
        using var latest = new Latest();
        var first = latest.Begin(Token);
        Assert.True(first.IsLatest);
        Assert.False(first.Token.IsCancellationRequested);

        var second = latest.Begin(Token);
        Assert.False(first.IsLatest);
        Assert.True(first.Token.IsCancellationRequested);     // its request is given up
        Assert.True(second.IsLatest);

        latest.End();
        Assert.False(second.IsLatest);
        Assert.True(second.Token.IsCancellationRequested);
        Assert.False(default(Latest.Turn).IsLatest);
    }

    [Fact]
    public async Task An_answer_that_comes_late_is_dropped_even_when_its_request_could_not_be_stopped()
    {
        using var latest = new Latest();
        var shown = new List<string>();
        var slow = new TaskCompletionSource<string>();

        async Task ShowAsync(Task<string> answer)
        {
            var turn = latest.Begin(Token);
            var text = await answer;
            if (turn.IsLatest)
            {
                shown.Add(text);
            }
        }

        var first = ShowAsync(slow.Task);
        await ShowAsync(Task.FromResult("second folder"));
        slow.SetResult("first folder");     // ignores its token, as a request already answered does
        await first;

        Assert.Equal(["second folder"], shown);
    }

    [Fact]
    public void The_window_closing_ends_a_turn_too()
    {
        using var closing = new CancellationTokenSource();
        using var latest = new Latest();
        var turn = latest.Begin(closing.Token);
        closing.Cancel();
        Assert.True(turn.Token.IsCancellationRequested);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 15)]
    [InlineData(40, 15)]
    [InlineData(0, 1)]
    public void The_wait_before_trying_again_doubles_up_to_fifteen_seconds(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), Retries.PauseAfter(failures));

    [Fact]
    public void What_may_work_next_time_is_told_from_what_will_not()
    {
        using var asked = new CancellationTokenSource();
        Assert.True(Retries.IsPassing(new HttpRequestException("refused"), Token));
        Assert.True(Retries.IsPassing(new HttpRequestException("starting", null, System.Net.HttpStatusCode.ServiceUnavailable), Token));
        Assert.True(Retries.IsPassing(new HttpRequestException("busy", null, System.Net.HttpStatusCode.TooManyRequests), Token));

        // The engine answered, and said no: a picture that is not there is not asked for again.
        Assert.False(Retries.IsPassing(new HttpRequestException("gone", null, System.Net.HttpStatusCode.NotFound), Token));
        Assert.False(Retries.IsPassing(new HttpRequestException("not yours", null, System.Net.HttpStatusCode.Unauthorized), Token));
        Assert.True(Retries.IsPassing(new IOException("cut off"), Token));
        Assert.True(Retries.IsPassing(new System.Text.Json.JsonException("half an answer"), Token));
        Assert.True(Retries.IsPassing(new TaskCanceledException("timed out"), asked.Token));
        Assert.False(Retries.IsPassing(new InvalidOperationException("a mistake of ours"), Token));

        asked.Cancel();
        Assert.False(Retries.IsPassing(new OperationCanceledException(), asked.Token));       // given up here, on purpose
    }
}
