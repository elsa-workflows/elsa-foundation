using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using static Elsa.Actors.Persistence.Conformance.Context;
using Kinds = Elsa.Actors.Durable.Kinds;
using Message = Elsa.Actors.Core.Message;
using StartSpec = Elsa.Actors.Durable.StartSpec;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

/// <summary>The rules on one store, and an owner that runs what they admit when a case asks for it.</summary>
internal sealed class TestHost(HostSide side) : JobHost(side.Owner)
{
    private const string Tenant = HostSide.OutboxTenant;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    internal IDeliveryStore Store => side.Deliveries;
    internal IReadStore Reads => side.Reads;
    internal TestWorkflow Workflows { get; } = new(HostSide.Workflow);
    internal TestWorkflow Schedules { get; } = new(HostSide.Schedule);
    internal PreparedStartProofs Proofs { get; } = new(side.Deliveries, ContractScopes.Bind(Tenant));

    internal static Case Case(string name, Func<TestHost, Task> body) => new(name, Level.Required, async context =>
    {
        if (context.Provided is not IWorkflowTestStore provider) throw new SkipException("the store only runs workers");
        await using var host = new TestHost(await provider.OpenHost());
        await body(host);
    }, Partitions: 1);

    internal static StartSpec Spec(string? exclusiveKey = null) => new(HostSide.Workflow, "d") { ExclusiveKey = exclusiveKey };

    internal Task<Admission> StartAsync(string operation, string tenant = Tenant, TimeSpan? keepFor = null, string? exclusiveKey = null) =>
        Refusal(() => new RootStartAdmission(Store, Window, pressure: null).AdmitAsync(new(tenant, operation, Spec(exclusiveKey)) { KeepFor = keepFor }, default));

    internal Task<Admission?> StartProtectedAsync(string operation, StartSpec spec, ProtectRootStartAsync protect) =>
        new ProtectedRootAdmission(Store, Window, pressure: null).AdmitAsync(new(Tenant, operation, spec), protect, default, default);

    internal async Task<Admission> SendAsync(Admission workflow, string id, string kind = "note", string tenant = Tenant, string? payload = null) =>
        (await side.Send(new(tenant, workflow.Actor!.Value.Id, id, kind, payload ?? id), default))!;

    /// <summary>Sends a message and runs the workflow until it has received it.</summary>
    public override async Task TellAsync(Admission workflow, string id, string kind, string? payload = null)
    {
        var before = ReceivedBy(workflow).Count;
        await SendAsync(workflow, id, kind, payload: payload);
        await RunUntilAsync(() => ReceivedBy(workflow).Skip(before).Any(message => message.Kind == kind));
        // The turn is over, but its commit may not be.
        await RunAsync();
    }

    internal async Task<Admission> CommandAsync(Admission workflow, string operation, string kind, string? selection = null, bool held = false, bool retry = false)
    {
        var deadline = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
        return (await side.Operate(new(Tenant, workflow.Actor!.Value.Id, operation, kind, selection)
        {
            Reply = held ? new(ReplyTo.Of("node", Guid.NewGuid().ToString("N"), deadline), deadline) : null, RetryFailedDelivery = retry
        }, default))!;
    }

    /// <summary>Starts a workflow that waits for <paramref name="key"/>.</summary>
    internal async Task<Admission> WaitForAsync(string key, string operation, string tenant = Tenant)
    {
        var started = await StartAsync(operation, tenant);
        await SendAsync(started, key, TestWorkflow.Wait, tenant);
        await RunUntilAsync(() => ReceivedBy(started).Any(message => message.Kind == TestWorkflow.Wait));
        return started;
    }

    /// <summary>Starts a workflow and ends it.</summary>
    internal async Task<Admission> EndAsync(string operation, string tenant = Tenant)
    {
        var started = await StartAsync(operation, tenant);
        await SendAsync(started, "stop", TestWorkflow.End, tenant);
        await RunUntilAsync(() => ReceivedBy(started).Any(message => message.Kind == TestWorkflow.End));
        return started;
    }

    /// <summary>Deletes a workflow that ends or has ended.</summary>
    internal async Task DeleteAsync(Admission workflow)
    {
        await RunUntilAsync(async () => (await ReadAsync(workflow))?.Terminal is not null);
        var ended = (await ReadAsync(workflow))!.Terminal!;
        var selection = await SelectAsync((cursor, tenant, reference) => AdmissionFixtures.SealTerminal(cursor, tenant, reference, ended.Revision, ended.At), workflow);
        Equal(AdmissionOutcome.Accepted, (await CommandAsync(workflow, "delete " + workflow.Actor, Kinds.Delete, selection)).Outcome, "a Delete of the ended workflow");
        await RunUntilAsync(async () => await ReadAsync(workflow) is null);
    }

    /// <summary>What a read gives an operator who looks at the workflow.</summary>
    internal async Task<string> SelectAsync(Func<FoundationReadCursor, string, string, string> seal, Admission workflow) =>
        seal(await OpenCursorAsync(), Tenant, workflow.Actor!.Value.Id);

    internal async Task<RootReads> OpenReadsAsync(int pageSize = 2) => new(Reads, Store, await OpenCursorAsync(), pageSize);

    private async Task<FoundationReadCursor> OpenCursorAsync() =>
        (await Store.RunAsync((transaction, token) => transaction.ReadIssuerAsync(token), default, readOnly: true)).CreateReadCursor();

    internal async Task<ScheduleControlResult> ControlAsync(string key, long revision, bool set = true) =>
        await new RootSchedules(Store, HostSide.Schedule).ApplyScheduleControlAsync(ContractScopes.Bind(Tenant), "d", key, revision,
            set ? ScheduleControlKind.Set : ScheduleControlKind.Stop, set ? $$"""{"Revision":{{revision}},"Schedule":{},"Authority":"test"}""" : null);

    /// <summary>The workflow's checkpoint, or null when it has none.</summary>
    internal Task<TargetSnapshot?> ReadAsync(Admission workflow) => side.Read(Tenant, workflow.Actor!.Value.Id);
    internal Task WithLockedRoot(Admission workflow, Func<CancellationToken, Task> work) => side.WithLockedRoot(Tenant, workflow.Actor!.Value.Id, work);

    public override string EndKind => TestWorkflow.End;
    public override string ChildKind => TestWorkflow.Child;
    public override string JobKind => TestWorkflow.Job;
    public override string ShortJob => TestWorkflow.ShortJob;
    public override Task Gate { set => Workflows.Gate = value; }
    public override Task<Admission> StartJobActorAsync(string operation) => StartAsync(operation);
    public override Task SendStopAsync(Admission actor, string id, string kind) => SendAsync(actor, id, kind);
    public override Task ControlAsync(Admission actor, string operation, string kind) => CommandAsync(actor, operation, kind);
    public override Task<ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token) =>
        Reads.ReadStatusAsync(tenant, reference, token);

    public override IReadOnlyList<Message> ReceivedBy(Admission workflow) =>
        [.. Workflows.Received.Where(message => message.Actor == workflow.Actor).Select(message => message.Message)];

    /// <summary>Runs whatever is due.</summary>
    public override Task RunAsync() => side.Owner.RunAsync(Workflows, Schedules);

    public override Task RunUntilAsync(Func<bool> done) => RunUntilAsync(() => Task.FromResult(done()));

    public override async Task RunUntilAsync(Func<Task<bool>> done)
    {
        var limit = TimeSpan.FromSeconds(10);
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); !await done(); await Task.Delay(5))
        {
            That(watch.Elapsed < limit, $"the workflows did not get there; they received {string.Join(", ", Workflows.Received.Concat(Schedules.Received).Select(received => received.Message.Kind))}");
            await RunAsync();
        }
    }

    internal static async Task<Admission> Refusal(Func<Task<Admission?>> admit)
    {
        try { return (await admit())!; }
        catch (RootAdmissionRefused refused) { return refused.Admission; }
    }
}
