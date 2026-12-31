using Elsa.Actors.Durable;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

public sealed class PendingScopesTests
{
    private readonly PendingScopes _scopes = new(partitions: 4, TimeSpan.FromMinutes(1));

    [Fact]
    public void The_end_of_a_job_signals_only_a_partition_where_jobs_wait()
    {
        _scopes.Found(1, jobs: true);
        _scopes.Found(2, jobs: false);

        _scopes.SignalIfJobsWait(1);
        _scopes.SignalIfJobsWait(2);
        _scopes.SignalIfJobsWait(3);

        Assert.True(_scopes.TryTake(out var scope));
        Assert.Equal(1, scope);
        Assert.False(_scopes.TryTake(out _));
    }

    [Fact]
    public void A_job_that_was_added_during_an_empty_read_still_waits()
    {
        _scopes.Signal(1);
        Assert.True(_scopes.TryTake(out _));
        _scopes.Signal(1);
        _scopes.Found(1, jobs: false);
        Assert.True(_scopes.TryTake(out _));

        _scopes.SignalIfJobsWait(1);

        Assert.True(_scopes.HasPending);
    }
}
