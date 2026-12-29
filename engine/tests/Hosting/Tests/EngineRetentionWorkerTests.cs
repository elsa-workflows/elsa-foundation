using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Testing;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EngineRetentionWorkerTests
{
    private static readonly BoundScope Tenant = EmbeddedActorTenant.Bind("default");

    [Fact]
    public async Task Goes_page_after_page_until_none_is_left()
    {
        var policies = new Pages(3);

        await SweepAsync(policies, _ => new(true));

        Assert.Equal([null, "run-1", "run-2"], policies.Cursors);
    }

    [Fact]
    public async Task Stops_when_a_manager_turns_retention_off_during_a_sweep()
    {
        var policies = new Pages(3);

        await SweepAsync(policies, _ => new(policies.Cursors.Count < 2));

        Assert.Equal([null, "run-1"], policies.Cursors);
    }

    [Fact]
    public async Task Reports_the_runs_it_could_not_judge_once_per_sweep()
    {
        var logs = new RecordingLogger<EngineRetentionWorker>();

        await SweepAsync(new Pages(3) { Unreadable = 2 }, _ => new(true), logs);

        var warning = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("6 expired runs", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Waits_between_pages()
    {
        var clock = new FakeTimeProvider();
        var policies = new Pages(2);
        using var stop = new CancellationTokenSource();
        var run = Worker(policies, _ => new(true), clock).RunAsync(stop.Token);
        Assert.Equal([null], policies.Cursors);

        clock.Advance(TimeSpan.FromMilliseconds(99));
        Assert.Equal([null], policies.Cursors);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal([null, "run-1"], policies.Cursors);

        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Sweeps_again_after_a_storage_failure_that_the_provider_wrapped()
    {
        var clock = new FakeTimeProvider();
        var policies = new Pages(1) { Failure = new InvalidOperationException("Likely a transient failure.", new TimeoutException()) };
        using var stop = new CancellationTokenSource();
        var run = Worker(policies, _ => new(true), clock).RunAsync(stop.Token);
        Assert.Empty(policies.Cursors);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal([null], policies.Cursors);

        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Stops_and_says_so_after_any_other_failure()
    {
        var unavailable = false;

        await Worker(new Pages(1) { Failure = new InvalidOperationException("Broken.") }, _ => new(true), new FakeTimeProvider(),
            unavailable: () => unavailable = true).RunAsync(CancellationToken.None);

        Assert.True(unavailable);
    }

    // Everything but a wait on the clock completes at once here, so each advance of the clock runs one page.
    private static async Task SweepAsync(Pages policies, Func<CancellationToken, ValueTask<bool>> refresh,
        ILogger<EngineRetentionWorker>? logger = null)
    {
        var clock = new FakeTimeProvider();
        using var stop = new CancellationTokenSource();
        var run = Worker(policies, refresh, clock, logger).RunAsync(stop.Token);
        for (var page = 0; page < 5; page++) clock.Advance(TimeSpan.FromSeconds(1));
        await stop.CancelAsync();
        await run;
    }

    private static EngineRetentionWorker Worker(Pages policies, Func<CancellationToken, ValueTask<bool>> refresh, TimeProvider clock,
        ILogger<EngineRetentionWorker>? logger = null, Action? unavailable = null) =>
        new(policies, new WorkflowActor([]), Tenant, _ => new(true), refresh, unavailable ?? (() => { }), clock,
            logger ?? NullLogger<EngineRetentionWorker>.Instance);

    private sealed class Pages(int count) : IActorRetentionPolicies
    {
        internal List<string?> Cursors { get; } = [];
        internal int Unreadable { get; init; }
        internal Exception? Failure { get; set; }

        public ValueTask<ActorRetentionPage> DeleteExpiredAsync(BoundScope scope, IActorType actor, int limit, ActorRetentionCursor? from = null,
            CancellationToken cancellationToken = default)
        {
            if (Failure is { } failure)
            {
                Failure = null;
                return ValueTask.FromException<ActorRetentionPage>(failure);
            }

            Cursors.Add(from?.Reference);
            return new(new ActorRetentionPage(limit, Unreadable, Cursors.Count == count ? null : new(Cursors.Count, $"run-{Cursors.Count}")));
        }

        public ValueTask<ActorRetentionPolicy> ReadRetentionPolicyAsync(BoundScope scope, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<ActorRetentionPolicyChange> TryApplyRetentionPolicyAsync(BoundScope scope, long expectedRevision,
            ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
