using Elsa.Actors.Jobs;
using Xunit;

namespace Elsa.Actors.Tests.Jobs;

public sealed class JobEntryGateTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private readonly JobEntryGate _gate = new();

    // ---- entering ----

    [Fact]
    public void A_job_enters_while_entry_is_open()
    {
        using var attempt = new CancellationTokenSource();

        Assert.True(_gate.TryEnter(attempt, _gate.Epoch));
    }

    [Fact]
    public async Task No_job_enters_while_entry_is_closed()
    {
        using var attempt = new CancellationTokenSource();
        await _gate.Close().WaitAsync(Patience);

        Assert.False(_gate.TryEnter(attempt, _gate.Epoch));
    }

    [Fact]
    public async Task A_job_submitted_before_a_close_does_not_enter_after_entry_reopens()
    {
        using var attempt = new CancellationTokenSource();
        var submittedIn = _gate.Epoch;
        await _gate.Close().WaitAsync(Patience);
        _gate.Reopen();

        Assert.False(_gate.TryEnter(attempt, submittedIn));
    }

    [Fact]
    public async Task A_job_submitted_after_entry_reopens_enters()
    {
        using var attempt = new CancellationTokenSource();
        await _gate.Close().WaitAsync(Patience);
        _gate.Reopen();

        Assert.True(_gate.TryEnter(attempt, _gate.Epoch));
    }

    // ---- closing ----

    [Fact]
    public void Closing_with_no_job_inside_ends_at_once()
    {
        Assert.True(_gate.Close().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Closing_cancels_the_jobs_inside_and_ends_when_the_last_has_left()
    {
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        _gate.TryEnter(first, _gate.Epoch);
        _gate.TryEnter(second, _gate.Epoch);

        var closed = _gate.Close();
        _gate.Exit(first);

        Assert.False(await EndsSoon(closed));

        _gate.Exit(second);
        await closed.WaitAsync(Patience);

        Assert.True(first.IsCancellationRequested);
        Assert.True(second.IsCancellationRequested);
    }

    [Fact]
    public async Task A_job_that_left_before_the_close_is_not_cancelled()
    {
        using var attempt = new CancellationTokenSource();
        _gate.TryEnter(attempt, _gate.Epoch);
        _gate.Exit(attempt);

        await _gate.Close().WaitAsync(Patience);

        Assert.False(attempt.IsCancellationRequested);
    }

    // The host closes entry once per run, so it does not produce a second close of closed entry today.
    [Fact]
    public async Task Closing_closed_entry_starts_no_new_epoch()
    {
        await _gate.Close().WaitAsync(Patience);
        var epoch = _gate.Epoch;

        await _gate.Close().WaitAsync(Patience);

        Assert.Equal(epoch, _gate.Epoch);
    }

    // The host closes entry once per run, so it does not produce a second close of closed entry today.
    [Fact]
    public async Task Closing_closed_entry_waits_for_the_same_jobs_and_both_waits_end()
    {
        using var attempt = new CancellationTokenSource();
        _gate.TryEnter(attempt, _gate.Epoch);
        var closed = _gate.Close();

        var closedAgain = _gate.Close();

        Assert.False(await EndsSoon(closedAgain));

        _gate.Exit(attempt);
        await closed.WaitAsync(Patience);
        await closedAgain.WaitAsync(Patience);
    }

    // The host reopens entry only after the task of its close has ended, so it does not produce this state today.
    [Fact]
    public async Task A_job_still_inside_when_entry_reopens_is_awaited_by_the_next_close()
    {
        using var attempt = new CancellationTokenSource();
        _gate.TryEnter(attempt, _gate.Epoch);
        _ = _gate.Close();
        _gate.Reopen();

        var closedAgain = _gate.Close();

        Assert.False(await EndsSoon(closedAgain));

        _gate.Exit(attempt);
        await closedAgain.WaitAsync(Patience);
    }

    // ---- a close never faults, and the call returns before a job has handled its cancellation ----

    [Fact]
    public async Task Closing_does_not_fault_when_a_job_inside_has_disposed_its_attempt()
    {
        var attempt = new CancellationTokenSource();
        _gate.TryEnter(attempt, _gate.Epoch);
        attempt.Dispose();

        var closed = _gate.Close();
        _gate.Exit(attempt);

        await closed.WaitAsync(Patience);
    }

    [Fact]
    public async Task Closing_does_not_fault_when_a_job_fails_while_it_is_cancelled()
    {
        using var attempt = new CancellationTokenSource();
        using var registration = attempt.Token.Register(() => throw new InvalidOperationException("cleanup failed"));
        _gate.TryEnter(attempt, _gate.Epoch);

        var closed = _gate.Close();
        _gate.Exit(attempt);

        await closed.WaitAsync(Patience);
    }

    [Fact]
    public async Task The_call_that_closes_returns_before_a_job_has_handled_its_cancellation()
    {
        using var attempt = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var handled = false;
        using var registration = attempt.Token.Register(() =>
        {
            release.Wait(Patience);
            Volatile.Write(ref handled, true);
        });
        _gate.TryEnter(attempt, _gate.Epoch);

        var closed = _gate.Close();
        var handledWhenTheCallReturned = Volatile.Read(ref handled);
        release.Set();
        _gate.Exit(attempt);
        await closed.WaitAsync(Patience);

        Assert.False(handledWhenTheCallReturned);
    }

    // A wait that must not end is given this long to end wrongly. A correct gate never fails the check, however slow
    // the machine is: only a broken one can slip through on a machine that is slower than this.
    private static async Task<bool> EndsSoon(Task wait) =>
        await Task.WhenAny(wait, Task.Delay(TimeSpan.FromMilliseconds(250))) == wait;
}
