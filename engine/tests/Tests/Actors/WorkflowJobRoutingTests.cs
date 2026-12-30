using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Xunit;
using CoreActor = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Tests.Actors;

public sealed class WorkflowJobRoutingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Only_a_current_schedule_can_run_its_job(bool hasSchedule, bool current)
    {
        var dispatch = Dispatch("schedule", "committed");
        var schedule = hasSchedule ? new JobSchedule("orders", "daily") : null;
        var actor = new Actor("schedule");
        var handlers = new Handlers(new(actor, "publish", schedule));
        using var stop = new CancellationTokenSource();
        var checks = 0;
        var routing = new WorkflowJobRouting(handlers, actor.Type, (job, reference, candidate, token) =>
        {
            checks++;
            Assert.Equal(new JobSource("blue", 2, "physical"), job);
            Assert.Equal("external", reference.Id);
            Assert.Equal(schedule, candidate);
            Assert.Equal(stop.Token, token);
            return ValueTask.FromResult(current);
        });

        var route = await routing.FindAsync(JobCandidate.From(dispatch), stop.Token);

        Assert.Equal(new WaitingJob("blue", "schedule", new("external"), "send", "type data", "args", 99, "committed"), handlers.Seen);
        Assert.Equal(hasSchedule ? 1 : 0, checks);
        if (current) Assert.Equal(new JobRoute(actor, "publish"), route);
        else Assert.Null(route);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Ordinary_jobs_require_the_right_origin_and_skip_the_schedule_lookup(bool carrier, bool detached)
    {
        var actor = new Actor("ordinary");
        var handlers = new Handlers(new(actor, "send"), carrier);
        var routing = new WorkflowJobRouting(handlers, "schedule", (_, _, _, _) => throw new InvalidOperationException());
        var dispatch = Dispatch(actor.Type, null) with { DetachedOrigin = detached ? new("blue", 1, "starter", 1) : null };

        var route = await routing.FindAsync(JobCandidate.From(dispatch), CancellationToken.None);

        if (carrier == detached) Assert.Equal(new JobRoute(actor, "send"), route);
        else
        {
            Assert.Null(route);
            Assert.Null(handlers.Seen);
        }
    }

    private static QueuedWorkerDispatch Dispatch(string type, string? state) =>
        new(new(new("blue", 2, "physical", 1, "send", 1), 0), type, "args", "ticket",
            new("external", type, "type data", [], null, null), 99, state);

    private sealed class Handlers(JobHandler handler, bool carrier = false) : IJobHandlers
    {
        public WaitingJob? Seen { get; private set; }
        public bool CarriesWorkForItsStarter(string actorType, string typeData) => carrier;

        public ValueTask<JobHandler?> FindAsync(WaitingJob job, CancellationToken token)
        {
            Seen = job;
            return ValueTask.FromResult<JobHandler?>(handler);
        }
    }

    private sealed class Actor(string type) : CoreActor.IActorType
    {
        public string Type => type;
        public bool Withholds(CoreActor.ActorHeader header) => throw new NotSupportedException();
        public ValueTask TurnAsync(CoreActor.IActorTurn turn, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(CoreActor.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public CoreActor.RestorePlan RestoreWaits(CoreActor.ActorHeader header, string state) => throw new NotSupportedException();
        public long TerminalGrowth(CoreActor.ActorHeader header, string state) => throw new NotSupportedException();
        public bool ProtectsDeletion(CoreActor.ActorHeader header, string state, long now) => throw new NotSupportedException();
    }
}
