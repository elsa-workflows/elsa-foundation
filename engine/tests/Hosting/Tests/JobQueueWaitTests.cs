using Elsa.Workflows.Engine.Serving;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;
using Parallel = Elsa.Activities.Parallel.Activities.Parallel;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A run does not add a job to a full queue. The wait is part of its saved state.</summary>
public sealed class JobQueueWaitTests : IDisposable
{
    private readonly ServiceProvider _services = RegisteredParallelTests.Host.BuildServices(collection =>
        Activities.ActivityServiceCollectionExtensions.AddActivity<SelectiveItemRetryTests.BackgroundItem>(collection));
    private Native.Workflow _workflow;
    private readonly List<string> _calls = [];
    private bool _full = true;

    public JobQueueWaitTests() => _workflow = Map();

    private Native.Workflow Map(params Elsa.Workflows.Runtime.Core.Models.RuntimeVariableDeclaration[] variables)
    {
        var branches = new[] { Branch("job", "Tests.BackgroundItem"), Branch("inline", "Tests.Leaf") };
        var root = Node("parallel", "Elsa.Parallel",
            structure: Structure(Parallel.StructureKind, new
            {
                branches = branches.Select(branch => new { name = branch.ExecutableNodeId, activity = branch.ExecutableNodeId }),
                threshold = (int?)null
            }),
            slots: branches.Select(branch => Slot(Parallel.BranchSlotName(branch.ExecutableNodeId), branch)).ToArray());
        return NativeExecutableMapper.Map(Executable(root, variables), EngineHostCapabilities.All, null,
            activityRegistry: _services.GetRequiredService<Activities.IActivityRegistry>());

        static Elsa.Workflows.Runtime.Core.Models.ExecutableNode Branch(string id, string type) =>
            Node(id, type, descriptorType: Activities.ActivityRegistry.CatalogConsumer);
    }

    [Fact]
    public async Task A_job_waits_for_room_while_another_branch_goes_on()
    {
        var started = await NativeTurn.StartAsync(Open(), _workflow);
        Assert.Empty(started.Jobs);
        Assert.Equal(["inline"], _calls);
        var look = AssertWaits(started, seconds: 1, tries: 1);

        var again = await started.DeliverAtAsync(Open(), started.Now + 1000, look);
        Assert.Empty(again.Jobs);
        look = AssertWaits(again, seconds: 2, tries: 2);

        _full = false;
        var resumed = await again.DeliverAtAsync(Open(), again.Now + 2000, look);
        Assert.Single(resumed.Jobs);
        Assert.Null(resumed.Native.JobQueueWait);
        Assert.Empty(resumed.Recalled);
        Assert.Equal(Contract.ActorStatus.Finished, (await resumed.FinishJobsAsync(Open())).Status);
        Assert.Equal(["inline", "job"], _calls);
    }

    [Fact]
    public async Task A_full_queue_of_one_pool_does_not_hold_up_the_jobs_of_another()
    {
        var model = Open(pool: "mail");

        var started = await NativeTurn.StartAsync(model, _workflow);

        Assert.Equal("mail", started.JobPools[Assert.Single(started.Jobs).Key]);
        Assert.Equal("mail", Assert.Single(model.RestoreWaits(started.Instance, started.State).Jobs).Pool);
    }

    [Theory]
    [InlineData(null, "batch")]
    [InlineData("mail", "mail")]
    public async Task A_job_without_a_pool_goes_to_the_pool_of_its_workload_class(string? own, string expected)
    {
        var model = Open(own);

        var started = await NativeTurn.StartAsync(model, _workflow, jobPool: "batch");

        Assert.Equal(expected, started.JobPools[Assert.Single(started.Jobs).Key]);
        Assert.Equal(expected, Assert.Single(model.RestoreWaits(started.Instance, started.State).Jobs).Pool);
    }

    [Fact]
    public async Task A_job_waits_for_room_in_the_pool_of_its_workload_class()
    {
        AssertWaits(await NativeTurn.StartAsync(Open(fullPool: "batch"), _workflow, jobPool: "batch"), seconds: 1, tries: 1);

        Assert.Single((await NativeTurn.StartAsync(Open(fullPool: "batch"), _workflow)).Jobs);
    }

    [Fact]
    public async Task Any_turn_starts_the_job_once_the_queue_has_room()
    {
        var started = await NativeTurn.StartAsync(Open(), _workflow);
        var look = AssertWaits(started, seconds: 1, tries: 1);
        // A second turn while the queue is full does not schedule a second look.
        var other = await started.DeliverAsync(Open());
        Assert.Empty(other.Sent);
        Assert.Equal(started.Native.JobQueueWait, other.Native.JobQueueWait);

        _full = false;
        var resumed = await other.DeliverAsync(Open());
        // The stores refuse a job without a time limit, also when its activity declares none.
        Assert.NotNull(resumed.JobTimeouts[Assert.Single(resumed.Jobs).Key]);
        Assert.Equal([look.Id], resumed.Recalled);
        Assert.Null(resumed.Native.JobQueueWait);
    }

    [Fact]
    public async Task A_cancelled_run_takes_its_next_look_back()
    {
        var started = await NativeTurn.StartAsync(Open(), _workflow);
        var look = AssertWaits(started, seconds: 1, tries: 1);
        var cancelled = await started.DeliverAsync(Open(), new Contract.Message("cancel", Native.NativeKinds.Cancel, null));
        Assert.Equal(Contract.ActorStatus.Cancelled, cancelled.Status);
        Assert.Equal([look.Id], cancelled.Recalled);
        Assert.Empty(cancelled.Jobs);
    }

    [Fact]
    public async Task A_recovered_run_gets_its_next_look_back()
    {
        var started = await NativeTurn.StartAsync(Open(), _workflow);
        var look = AssertWaits(started, seconds: 1, tries: 1);
        var timer = Assert.Single(Open().RestoreWaits(started.Instance, started.State).Timers);
        Assert.Equal(new(look.Id, Native.NativeKinds.Continue, null, started.Now + 1000), timer);
    }

    [Theory]
    [InlineData(Elsa.Workflows.Runtime.Core.Models.WellKnownRuntimeDurableValueStorageDrivers.Memory, 1)]
    [InlineData(Elsa.Workflows.Runtime.Core.Models.WellKnownRuntimeDurableValueStorageDrivers.Json, 0)]
    public async Task A_run_with_a_memory_only_value_does_not_wait_for_room_because_the_value_would_start_over(string driver, int jobs)
    {
        _workflow = Map(StoredVariable(driver, "token", "Token", "none", "String"));

        Assert.Equal(jobs, (await NativeTurn.StartAsync(Open(), _workflow)).Jobs.Count);
    }

    public void Dispose() => _services.Dispose();

    private static Contract.Message AssertWaits(NativeTurn turn, int seconds, int tries)
    {
        var look = Assert.Single(turn.Sent).Message;
        Assert.Equal(Native.NativeKinds.Continue, look.Kind);
        Assert.Equal(new(look.Id, turn.Now + seconds * 1000, tries), turn.Native.JobQueueWait);
        return look;
    }

    /// <param name="pool">The pool of the job.</param>
    /// <param name="fullPool">The pool that can be full. Null is the default pool.</param>
    private Native.NativeExecutionModel Open(string? pool = null, string? fullPool = null) => new(new Native.WorkflowRegistry().Add(_workflow), new FixtureNativeOptions
    {
        HostedComposites = new InstalledComposites(_services.GetRequiredService<IServiceScopeFactory>()),
        JobPool = _ => pool,
        JobQueueIsFull = asked => asked == fullPool && _full,
        RunRegisteredLeaf = (call, _) =>
        {
            _calls.Add(call.Node);
            return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done"));
        }
    });
}
