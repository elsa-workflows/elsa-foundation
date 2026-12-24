using System.Text.Json.Nodes;
using Contract = Kernel.Foundation.Contracts;
using Models = Kernel.Model.Contracts;

namespace Kernel.Native;

public sealed record NativeOutbound(Contract.ActorRef Actor, string Frame, string Node, string IterationPath, int Attempt,
    string EffectKey, OutboundEffect Effect);

/// <summary>Fixture operations addressed to the test host through the ordinary reply effect.</summary>
public static class PrototypeEffects
{
    private abstract record Operation;
    private sealed record Emission(string Channel, JsonNode? Item) : Operation;
    private sealed record Outbound(NativeOutbound Send) : Operation;

    // The test turn reads the typed payload in memory. Only the original item may reach the reply transport.
    public static Effect Emit(string channel, JsonNode? item) =>
        new RegisteredResponseEffect(JsonValue.Create<Operation>(new Emission(channel, item)));

    public static Effect Send(ActivityContext context, OutboundEffect effect) =>
        new RegisteredResponseEffect(JsonValue.Create<Operation>(new Outbound(new(context.Instance, context.FrameId,
            context.NodeId, context.IterationPath, context.Attempt, context.EffectKey, effect))));

    internal static bool TryApply(object? item, Action<string, object?> emit, Action<NativeOutbound>? outbound)
    {
        if (item is not JsonValue json || !json.TryGetValue<Operation>(out var operation)) return false;
        switch (operation)
        {
            case Emission reply:
                emit(reply.Channel, reply.Item);
                return true;
            case Outbound send:
                outbound?.Invoke(send.Send);
                return true;
            default:
                throw new InvalidOperationException("Unknown fixture effect.");
        }
    }
}

/// <summary>Runs the real Native model with a test transport for its ordinary reply effect.</summary>
public sealed class PrototypeEffectModel(NativeExecutionModel model, Action<NativeOutbound>? outbound = null)
    : Models.IExecutionModel, Models.IModelMetadata, Models.IModelTerminalDeletionGuard, Models.ISimpleModelMigration
{
    public string Key => model.Key;
    public Type StateType => model.StateType;
    public int StateVersion => model.StateVersion;
    public int CheckpointVersion(object state) => ((Models.IExecutionModel)model).CheckpointVersion(state);
    public object CreateState(Models.WorkflowStart start) => model.CreateState(start);
    public object UpgradeState(string state, int fromVersion) => model.UpgradeState(state, fromVersion);
    public ValueTask TurnAsync(Models.ITurn turn, CancellationToken cancellationToken) =>
        model.TurnAsync(new EffectTurn(turn, outbound), cancellationToken);
    public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => model.ExecuteJobAsync(job, cancellationToken);
    public Contract.RestorePlan RestoreWaits(Models.InstanceInfo instance, object state) => model.RestoreWaits(instance, state);
    public long TerminalGrowth(Models.InstanceInfo instance, object state) => model.TerminalGrowth(instance, state);
    public bool HandlesMetadata(Contract.Message message) => model.HandlesMetadata(message);
    public ValueTask MetadataAsync(Models.ITurn turn, Contract.ActorStatus status, long? endedAt, CancellationToken cancellationToken) =>
        model.MetadataAsync(new EffectTurn(turn, outbound), status, endedAt, cancellationToken);
    public void TerminateMetadata(object state) => model.TerminateMetadata(state);
    public bool ProtectsDeletion(object state, long? endedAt, long now) => model.ProtectsDeletion(state, endedAt, now);
    public bool HasExternalDeletionGuard => ((Models.IModelTerminalDeletionGuard)model).HasExternalDeletionGuard;
    public ValueTask<bool> ProtectsTerminalDeletionAsync(Contract.ActorHeader header, object state, long now, CancellationToken cancellationToken) =>
        ((Models.IModelTerminalDeletionGuard)model).ProtectsTerminalDeletionAsync(header, state, now, cancellationToken);
    public string? ValidateMigration(Models.InstanceInfo source, object state, string target) => model.ValidateMigration(source, state, target);
    public string? ValidateMigration(Models.InstanceInfo source, object state, string target, out string? targetExecutableSelection) =>
        model.ValidateMigration(source, state, target, out targetExecutableSelection);
    public string? PrepareMigration(Models.InstanceInfo source, object state, string target, out string? targetExecutableSelection,
        out object? preparedState) => model.PrepareMigration(source, state, target, out targetExecutableSelection, out preparedState);

    private sealed class EffectTurn(Models.ITurn turn, Action<NativeOutbound>? outbound) : Models.ITurn
    {
        public Models.InstanceInfo Instance => turn.Instance;
        public long Now => turn.Now;
        public IReadOnlyList<Contract.Message> Inbox => turn.Inbox;
        public object State { get => turn.State; set => turn.State = value; }
        public object? Ambient => turn.Ambient;
        public object? Memory { get => turn.Memory; set => turn.Memory = value; }

        public void Emit(string channel, object? item)
        {
            if (channel != "response" || !PrototypeEffects.TryApply(item, turn.Emit, outbound)) turn.Emit(channel, item);
        }

        public void Reply(Contract.Message message, string channel, object? item) => turn.Reply(message, channel, item);
        public string Send(Contract.ActorRef target, string kind, object? payload, long? dueAt) => turn.Send(target, kind, payload, dueAt);
        public void Recall(string id) => turn.Recall(id);
        public Contract.ActorRef Start(Models.WorkflowStart start, Contract.Placement placement, bool detached) => turn.Start(start, placement, detached);
        public void StartJob(string key, object? arguments, TimeSpan? timeout) => turn.StartJob(key, arguments, timeout);
        public void CancelJob(string key) => turn.CancelJob(key);
        public void Hold(Contract.Message message) => turn.Hold(message);
        public void Subscribe(string key, string wait, bool keep) => turn.Subscribe(key, wait, keep);
        public void Unsubscribe(string key, string wait) => turn.Unsubscribe(key, wait);
        public string Publish(string key, string? payload, TimeSpan keepFor) => turn.Publish(key, payload, keepFor);
        public void Record(object entry) => turn.Record(entry);
        public void CaptureAssignment(Contract.ActorAssignmentCapture assignment) => turn.CaptureAssignment(assignment);
        public void Rebind(string workflow) => turn.Rebind(workflow);
        public void SetLabel(string name, string? value) => turn.SetLabel(name, value);
        public bool TrySetCorrelationAndInstanceName(string? correlationId, string? instanceName) =>
            turn.TrySetCorrelationAndInstanceName(correlationId, instanceName);
        public bool TryReadInstanceName(out string? value) => turn.TryReadInstanceName(out value);
        public void SetStatus(Contract.ActorStatus status, string? subStatus, object? output) => turn.SetStatus(status, subStatus, output);
        public void SetChildNoticeMetadata(string metadata) => turn.SetChildNoticeMetadata(metadata);
        public void RecordOutput(object output) => turn.RecordOutput(output);
    }
}
