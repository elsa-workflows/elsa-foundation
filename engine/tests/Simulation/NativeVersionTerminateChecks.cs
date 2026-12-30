using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Elsa.Workflows.Engine.Model;
using ActorCore = Elsa.Actors.Core;
using PublicModel = Elsa.Workflows.Engine.Core;
using Workflow = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using WorkflowRuntime = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowRuntime;
using static Elsa.Workflows.Engine.Testing.NativeTerminalFixture;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Simulation;

internal static class NativeVersionTerminateChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        await RunCase(Kind.NativeUpgrade, check);
        await RunCase(Kind.ExplicitFallback, check);
        await RunCase(Kind.WithoutMetadata, check);
    }

    private enum Kind { NativeUpgrade, ExplicitFallback, WithoutMetadata }

    private static async Task RunCase(Kind kind, Action<bool, string> check)
    {
        const long now = 1_702_312_000_000;
        const int growth = 30;
        var title = $"C1 {kind}";
        var fallback = kind == Kind.ExplicitFallback;
        var withoutMetadata = kind == Kind.WithoutMetadata;
        var expands = kind != Kind.NativeUpgrade;
        var store = new InMemoryStore(1, () => now);
        var bound = ContractScopes.Bind("native-version-terminate");
        var requests = new Requests("version-terminate");
        var ingress = new InMemoryIngress(store, requests, "successor",
            (_, command) => command is ActorCore.Kinds.Terminate or ActorCore.Kinds.Delete or ActorCore.Kinds.Suspend);
        var reads = new ActorList(store, 16);
        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow("root", TestWf.Parallel("parallel", null,
                TestWf.Node<Gate>("idle"),
                TestWf.Dispatch("child", "descendant", wait: true))))
            .Add(Wf.Workflow("descendant", TestWf.Event("wait", "never-delivered")));
        var native = new NativeExecutionModel(registry, new NativeOptions());
        var version = native.StateVersion;
        var writer = new ObservedNative(native, version, growth);
        var reader = new ObservedNative(native, version + 1, growth, expands ? 65_536 : 0);
        var firstActor = new Workflow([writer]);
        var nextActor = new Workflow(withoutMetadata ? [new StateOnlyNative(reader)] : [reader]);
        var opened = await new WorkflowRuntime(ingress, reads).StartAsync(bound, "start", NativeExecutionModel.Start("root"));
        var reference = opened.Actor ?? throw new InvalidOperationException("The workflow start was refused.");
        var target = new ActorCore.Target.Ref(reference);
        var root = store.FoundationTarget(bound.Tenant, reference.Id)!.Id;
        var terminal = new List<TurnCommit>();
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (!landed) return;
            terminal.AddRange(batch.Turns.Where(turn => turn.Instance == root && turn.Row?.Status == InstanceStatus.Cancelled &&
                turn.Sent.Any(message => message.Kind == Kinds.Terminate)));
        });

        string child;
        InstanceRow saved;
        ActorCore.ActorHeader savedHeader;
        long originalGrowth;
        await using (var first = await Own("writer", firstActor))
        {
            await DriveUntil(first, () => Row(root) is { Children: { } children } &&
                ChildRegistry.Read(children).SingleOrDefault() is { } child && Row(child.Id)?.Status == InstanceStatus.Running);
            var staged = Row(root)!;
            child = ChildRegistry.Read(staged.Children).Single().Id;
            var state = State(staged);
            var header = (await reads.GetAsync(bound, reference))!.Header;
            originalGrowth = firstActor.TerminalGrowth(header, staged.State);
            var padSize = checked((int)(Envelope - originalGrowth -
                RowBytes(staged, PublicHeaderReserve)));
            await Send("grow", ReceiptModel.Grow, padSize);
            await DriveUntil(first, () => ReceiptModel.PaddingOf(State(Row(root)!)).Length == padSize);
            saved = Row(root)!;
            savedHeader = (await reads.GetAsync(bound, reference))!.Header;
            Console.WriteLine($"{title} v{System.Text.Json.Nodes.JsonNode.Parse(savedHeader.TypeData)?["Version"]} revision {saved.Revision}, " +
                $"status {saved.Status}, state {Encoding.UTF8.GetByteCount(saved.State)}, terminal growth {originalGrowth}");
            Verify(saved.Status == InstanceStatus.Running && HasNativeHeader(savedHeader, version) &&
                ReceiptModel.IsOpen(State(saved)) && originalGrowth == growth && RowBytes(saved, PublicHeaderReserve) + originalGrowth ==
                    Envelope,
                "the preceding owner commits its version and an exact-envelope live checkpoint with an open receipt");
        }

        var upgraded = reader.UpgradeState(saved.State, version);
        var upgradedJson = JsonSerializer.Serialize(upgraded, native.StateType);
        var delta = Encoding.UTF8.GetByteCount(upgradedJson) - Encoding.UTF8.GetByteCount(saved.State);
        // The expanding upgrade adds a second open receipt.
        var terminalGrowth = expands ? growth * 2 : growth;
        var projected = nextActor.TerminalGrowth(savedHeader, saved.State);
        Verify((expands ? delta >= 65_536 : upgradedJson == saved.State) &&
            projected == (withoutMetadata ? 0 : terminalGrowth + delta),
            withoutMetadata ? "the projection preserves model growth when termination does not rewrite state"
                : "the projection reserves the UTF-8 difference plus the post-upgrade metadata growth");
        if (fallback)
        {
            reader.TerminateMetadata(upgraded);
            var expandedTerminal = saved with { State = JsonSerializer.Serialize(upgraded, native.StateType), Children = null };
            Verify(RowBytes(expandedTerminal, HeaderBytes(savedHeader)) > Envelope,
                "the deliberately expanded model would exceed the ending envelope on the preceding checkpoint");
        }
        reader.ResetObservations();

        // Select the existing version-unavailable route explicitly before taking ownership of an incompatible row.
        var successorActor = fallback ? new Workflow([]) : nextActor;
        var priorRevision = saved.Revision;
        var retainedHeader = savedHeader;
        Task<ActorCore.Reply>? terminationReply = null;
        if (fallback)
            await Send("ordinary", "before-terminate", "pending");
        if (kind == Kind.NativeUpgrade)
            await Terminate();
        await using var successor = await Own("successor", successorActor);
        if (fallback)
        {
            await successor.WokenAsync(null);
            await successor.RunAsync();
            var checkpoint = Row(root)!;
            var inbox = await reads.InboxAsync(bound, reference);
            Verify(inbox.Items is [{ Id: "ordinary", State: ActorCore.DeliveryState.Pending }] &&
                checkpoint.Status == InstanceStatus.Running && checkpoint.State == saved.State && checkpoint.Revision == saved.Revision,
                "the unavailable model defers the earlier ordinary input and preserves the committed checkpoint");
            priorRevision = checkpoint.Revision;
            await Terminate();
        }
        if (withoutMetadata)
        {
            var selected = (await reads.GetAsync(bound, reference))!.Selection;
            await Send("suspend", ActorCore.Kinds.Suspend, new ActorCore.OperatorCommand(selected));
            await DriveUntil(successor, () => Row(root)!.Revision > saved.Revision);
            var suspended = Row(root)!;
            retainedHeader = (await reads.GetAsync(bound, reference))!.Header;
            Verify(suspended.Status == InstanceStatus.Running && suspended.State == saved.State &&
                HasNativeHeader(retainedHeader, version, suspended: true) && reader.UpgradeVersions.Count > 0,
                "a header-only Suspend commits on the expanding older checkpoint when the model has no metadata hook");
            priorRevision = suspended.Revision;
            reader.ResetObservations();
            await Terminate();
        }
        await DriveUntil(successor, () => Row(child)?.Status == InstanceStatus.Cancelled);
        if (terminationReply is not null)
            Verify((await terminationReply.WaitAsync(TimeSpan.FromSeconds(5))) is { Error: null, Item: "terminated and kept" },
                "the committed operator reply confirms protected ThenDelete");

        var ended = Row(root)!;
        var final = (await reads.GetAsync(bound, reference))!.Header;
        Console.WriteLine($"{title} ended {ended.Status}/{ended.Revision}, child {Row(child)?.Status}, " +
            $"ordinary turns {reader.OrdinaryRootTurns}, upgrade calls {string.Join(",", reader.UpgradeVersions)}, " +
            $"ending writes {string.Join(",", terminal.Select(t => $"{t.Expected}->{t.Row?.Revision} / sends {t.Sent.Count}"))}");
        Verify(ended is { Status: InstanceStatus.Cancelled, Retired: false } && terminal is [var turn] && turn.Expected == priorRevision && turn.Row?.Revision == priorRevision + 1 &&
            turn.Sent.Where(message => message.Kind == Kinds.Terminate).ToArray() is [var terminate] &&
            terminate.CascadeOrigin && terminate.Sender == root && terminate.SenderCreation == saved.Creation &&
            terminate.Target.Id == child && terminate.TargetCreation == Row(child)?.Creation &&
            Row(child)?.Status == InstanceStatus.Cancelled && reader.OrdinaryRootTurns == 0,
            "the successor commits cancellation and the bound descendant terminate before any ordinary root turn");

        if (expands)
            Verify(reader.UpgradeVersions.Count == 0 && reader.MetadataTerminations == 0 &&
                ended.State == saved.State && final.TypeData == retainedHeader.TypeData &&
                HasNativeHeader(final, version, suspended: withoutMetadata) && ReceiptModel.IsOpen(State(ended)),
                "termination preserves the opaque state, previous header and the open receipt");
        else
            Verify(reader.UpgradeVersions.Count > 0 && reader.UpgradeVersions.All(from => from == version) &&
                reader.MetadataTerminations == 1 && reader.TerminatedAnUpgradedState &&
                HasNativeHeader(final, reader.StateVersion) && ReceiptModel.IsClosed(State(ended)),
                "termination upgrades the previous version and closes the receipt");

        var terminalBytes = RowBytes(ended, HeaderBytes(final));
        Console.WriteLine($"{title} terminal bytes {terminalBytes} of {Envelope}");
        Verify(terminalBytes <= Envelope, "the actual terminal projection stays inside the in-memory envelope");

        InstanceRow? Row(string id) => store.Instances.GetValueOrDefault(id);
        void Verify(bool condition, string description) => check(condition, $"{title}: {description}");
        async Task Terminate()
        {
            var selected = (await reads.GetAsync(bound, reference))!.Selection;
            if (withoutMetadata)
                await Send("terminate", ActorCore.Kinds.Terminate, new ActorCore.OperatorCommand(selected));
            else
                terminationReply = ingress.RequestAsync(bound, target, "terminate", ActorCore.Kinds.Terminate,
                    JsonSerializer.Serialize(new ActorCore.OperatorCommand(selected, ThenDelete: true, ExpectedTarget: reference)),
                    null, new ActorCore.RequestOptions(null, now + 1_000)).AsTask();
        }
        async Task Send(string id, string kind, object payload)
        {
            var result = await ingress.SendAsync(bound, target, id, kind, JsonSerializer.Serialize(payload));
            if (result.Outcome != ActorCore.AdmissionOutcome.Accepted)
                throw new InvalidOperationException($"The fixture delivery '{id}' was refused: {result.Reason}.");
        }
        async Task<IScopeActivation> Own(string node, Workflow actor) =>
            await new DurableHost([new Worker(node, 0, wire, new ActorAdapter(store, actor, (requests, node),
                supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported),
                new WorkerOptions { Monotonic = () => 0, Transport = new Replies(requests) })]).ActivateAsync(0)
            ?? throw new InvalidOperationException("The fixture owner failed to acquire its partition.");
    }

    private static async Task DriveUntil(IScopeActivation owner, Func<bool> finished)
    {
        await owner.WokenAsync(null);
        for (var pass = 0; pass < 32 && !finished(); pass++) await owner.RunAsync();
    }

    private static NativeState State(InstanceRow row) => JsonSerializer.Deserialize<NativeState>(row.State)!;
    private static bool HasNativeHeader(ActorCore.ActorHeader header, int version, bool suspended = false)
    {
        using var document = JsonDocument.Parse(header.TypeData);
        var value = document.RootElement;
        return value.GetProperty("Model").GetString() == "native" && value.GetProperty("Workflow").GetString() == "root" &&
            value.GetProperty("Version").GetInt32() == version && value.GetProperty("Suspended").GetBoolean() == suspended &&
            !header.Labels.ContainsKey("version");
    }

    private static int HeaderBytes(ActorCore.ActorHeader header) => Encoding.UTF8.GetByteCount(header.TypeData) +
        header.Labels.Sum(pair => Encoding.UTF8.GetByteCount(pair.Key) + Encoding.UTF8.GetByteCount(pair.Value));

    private sealed class Replies(Requests requests) : IReplyTransport
    {
        public void Send(string node, Reply reply) => requests.Receive(reply);
    }

    private sealed class StateOnlyNative(ObservedNative model) : PublicModel.IExecutionModel
    {
        public string Key => model.Key;
        public int StateVersion => model.StateVersion;
        public Type StateType => model.StateType;
        public object CreateState(PublicModel.WorkflowStart start) => model.CreateState(start);
        public object UpgradeState(string state, int fromVersion) => model.UpgradeState(state, fromVersion);
        public ValueTask TurnAsync(PublicModel.ITurn turn, CancellationToken token) => model.TurnAsync(turn, token);
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => model.ExecuteJobAsync(job, token);
        public ActorCore.RestorePlan RestoreWaits(PublicModel.InstanceInfo instance, object state) => model.RestoreWaits(instance, state);
        public long TerminalGrowth(PublicModel.InstanceInfo instance, object state) => 0;
    }

    private sealed class ObservedNative(NativeExecutionModel model, int version, int growth, int padding = 0)
        : ReceiptModel(model, run => run.Workflow == "root", growth)
    {
        internal readonly List<int> UpgradeVersions = [];
        private readonly HashSet<object> _upgraded = new(ReferenceEqualityComparer.Instance);
        internal bool TerminatedAnUpgradedState { get; private set; }
        internal int MetadataTerminations { get; private set; }
        internal int OrdinaryRootTurns { get; private set; }
        public override int StateVersion => version;
        public override object UpgradeState(string state, int fromVersion)
        {
            UpgradeVersions.Add(fromVersion);
            var upgraded = (NativeState)base.UpgradeState(state, fromVersion);
            if (padding != 0)
            {
                upgraded.Variables.Add("upgrade-padding", JsonValue.Create(new string('x', padding)));
                upgraded.Variables.Add(Receipt + "-of-the-upgrade", Open);
            }
            _upgraded.Add(upgraded);
            return upgraded;
        }
        public override ValueTask TurnAsync(PublicModel.ITurn turn, CancellationToken cancellationToken)
        {
            if (turn.Instance.Workflow == "root") OrdinaryRootTurns++;
            return base.TurnAsync(turn, cancellationToken);
        }
        public override void TerminateMetadata(object state)
        {
            if (IsOpen((NativeState)state))
            {
                MetadataTerminations++;
                TerminatedAnUpgradedState = _upgraded.Contains(state);
            }
            base.TerminateMetadata(state);
        }
        internal void ResetObservations()
        {
            UpgradeVersions.Clear();
            _upgraded.Clear();
            TerminatedAnUpgradedState = false;
            MetadataTerminations = 0;
        }
    }
}
