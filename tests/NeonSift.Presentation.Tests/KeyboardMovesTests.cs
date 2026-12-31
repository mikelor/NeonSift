namespace NeonSift.Presentation.Tests;

public sealed class KeyboardMovesTests
{
    [Fact]
    public void An_arrival_after_an_arrow_key_is_a_move_with_what_was_held_when_the_key_was_pressed()
    {
        var moves = new KeyboardMoves();

        moves.Pressed(ctrl: false, shift: true, now: 1000);

        // However late, within reason: the keys may have been let go long before.
        Assert.Equal((false, true), moves.Arrived(now: 1900));
        Assert.Null(moves.Arrived(now: 1901));          // one press, one move
    }

    [Fact]
    public void An_arrival_nothing_was_pressed_for_is_not_a_move()
    {
        var moves = new KeyboardMoves();

        Assert.Null(moves.Arrived(now: 5));

        moves.Pressed(ctrl: true, shift: false, now: 10);
        Assert.Equal((true, false), moves.Arrived(now: 20));
        Assert.Null(moves.Arrived(now: 30));
    }

    [Fact]
    public void Two_presses_before_the_first_arrival_are_two_moves_in_their_order()
    {
        var moves = new KeyboardMoves();

        moves.Pressed(ctrl: false, shift: true, now: 100);
        moves.Pressed(ctrl: true, shift: true, now: 130);

        Assert.Equal((false, true), moves.Arrived(now: 200));
        Assert.Equal((true, true), moves.Arrived(now: 210));
        Assert.Null(moves.Arrived(now: 220));
    }

    [Fact]
    public void A_press_that_went_nowhere_is_not_taken_for_a_click_that_follows()
    {
        // Shift with Right on the last photo: the keyboard stays. Then a pointer is pressed on another photo.
        var moves = new KeyboardMoves();
        moves.Pressed(ctrl: false, shift: true, now: 100);

        moves.Forget();

        Assert.Null(moves.Arrived(now: 150));
    }

    [Fact]
    public void A_press_that_went_nowhere_is_forgotten_by_its_age_and_does_not_shift_the_presses_after_it()
    {
        var moves = new KeyboardMoves();
        moves.Pressed(ctrl: false, shift: true, now: 0);

        Assert.Null(moves.Arrived(now: KeyboardMoves.Longest));

        // An old press at the edge, then a new one that moves: the arrival is the new one's.
        moves.Pressed(ctrl: false, shift: true, now: 10_000);
        moves.Pressed(ctrl: false, shift: false, now: 10_000 + KeyboardMoves.Longest);
        Assert.Equal((false, false), moves.Arrived(now: 10_050 + KeyboardMoves.Longest));
    }
}
