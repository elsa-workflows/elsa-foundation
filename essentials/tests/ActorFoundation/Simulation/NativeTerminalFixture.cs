using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Kernel.Native;
using Contract = Kernel.Foundation.Contracts;
using PublicModel = Kernel.Model.Contracts;

namespace Kernel.Testing;

internal static class NativeTerminalFixture
{
    internal const long Envelope = 16_457_728;
    internal const int PublicHeaderReserve = HeaderLimits.VariableHeaderReserve;

    internal static int Bytes(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(text);

    internal static long RowBytes(InstanceRow row, int variableHeader) =>
        16_384L + variableHeader
        + Math.Max(Bytes(row.Children), 384L * ChildRegistry.Read(row.Children).Count)
        + Math.Max(Bytes(row.Jobs), 12_416L * JobRegistry.Read(row.Jobs).Count)
        + (row.Cascade?.Entries.StorageBytes ?? 0)
        + Bytes(row.State) + Bytes(row.CustomHandles) + Bytes(row.CommitTimes) + Bytes(row.Model) + Bytes(row.Definition);

    /// <summary>Keeps its workflow running and waits for nothing.</summary>
    internal sealed class Idle : CompositeActivity
    {
        protected override void Execute(CompositeContext context) { }
        protected override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
            throw new InvalidOperationException("Idle has no authored children.");
    }

    internal sealed class Padding : CompositeActivity, ISignalledComposite
    {
        protected override void Execute(CompositeContext context) => context.SetState("");
        public bool CanAccept(CompositeContext context) => true;
        public void Accept(CompositeContext context, string messageId, CompositeSignal signal) =>
            context.SetState(new string('x', int.Parse(signal.Value!, CultureInfo.InvariantCulture)));
        protected override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
            throw new InvalidOperationException("Padding has no authored children.");
    }

    /// <summary>
    /// The Native model with receipts of its own in the runs that <paramref name="keeps"/> selects. A receipt is open until
    /// the run is terminated, which makes the state <paramref name="growth"/> bytes longer, and protects the run from deletion.
    /// </summary>
    internal class ReceiptModel(NativeExecutionModel native, Func<PublicModel.InstanceInfo, bool> keeps, int growth = 7)
        : PublicModel.IExecutionModel, PublicModel.IModelMetadata
    {
        internal const string Receipt = "receipt", Open = "open";

        internal static bool IsOpen(NativeState state) => Receipts(state).Any(IsOpen);
        internal static bool IsClosed(NativeState state) => Receipts(state) is { Length: > 0 } receipts && !receipts.Any(IsOpen);

        public string Key => native.Key;
        public Type StateType => native.StateType;
        public virtual int StateVersion => native.StateVersion;
        public object CreateState(PublicModel.WorkflowStart start) => native.CreateState(start);
        // The checks run a next version of the model whose state has the same shape.
        public virtual object UpgradeState(string state, int fromVersion) => Json.Read<NativeState>(state);
        public virtual async ValueTask TurnAsync(PublicModel.ITurn turn, CancellationToken cancellationToken)
        {
            await native.TurnAsync(turn, cancellationToken);
            if (keeps(turn.Instance) && turn.State is NativeState state) state.Variables.TryAdd(Receipt, Open);
        }
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => native.ExecuteJobAsync(job, cancellationToken);
        public Contract.RestorePlan RestoreWaits(PublicModel.InstanceInfo instance, object state) => native.RestoreWaits(instance, state);
        public long TerminalGrowth(PublicModel.InstanceInfo instance, object state) =>
            native.TerminalGrowth(instance, state) + (long)growth * Receipts((NativeState)state).Count(IsOpen);
        public virtual void TerminateMetadata(object state)
        {
            var variables = ((NativeState)state).Variables;
            foreach (var name in variables.Keys.Where(IsReceipt).ToArray())
                if (IsOpen(variables[name])) variables[name] = Open + new string('c', growth);
            native.TerminateMetadata(state);
        }
        public virtual bool ProtectsDeletion(object state, long? endedAt, long now) =>
            Receipts((NativeState)state).Length != 0 || native.ProtectsDeletion(state, endedAt, now);

        private static JsonNode?[] Receipts(NativeState state) => state.Variables.Where(entry => IsReceipt(entry.Key)).Select(entry => entry.Value).ToArray();
        private static bool IsReceipt(string variable) => variable.StartsWith(Receipt, StringComparison.Ordinal);
        private static bool IsOpen(JsonNode? receipt) => receipt?.GetValue<string>() == Open;
    }
}
