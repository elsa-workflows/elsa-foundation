using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// The rules of the values that workflows recorded: a payload can be read until its time is over, every read of one is recorded, and a value
/// outlives its payload.
/// </summary>
internal sealed class RecordedValues(IReadStore reads, IDeliveryStore store) : IActorRecordedValues
{
    private const int ExpiryBatch = 200;

    public async ValueTask<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(BoundScope scope, ActorRef actor, string activityExecution,
        CancellationToken token = default)
    {
        if (!FoundationRootCreator.IsGeneratedReference(actor.Id)) return [];
        var list = await reads.ListRecordedValuesAsync(scope.Tenant, actor.Id, activityExecution, token);
        return [.. list.Rows.Select(row => row.Value with { Status = StatusAt(row.Value.Status, row.ExpiresAt, list.AsOf) })];
    }

    public async ValueTask<ActorRecordedValuePayload?> ReadRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision,
        int ordinal, string subject, string correlation, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlation);
        if (!FoundationRootCreator.IsGeneratedReference(actor.Id)) return null;
        var key = new RecordedValueKey(scope.Tenant, actor.Id, activityExecution, revision, ordinal);
        return await store.RunAsync(async (transaction, ct) =>
        {
            if (await transaction.HoldRecordedValueAsync(key, ct) is not { } value) return null;
            var now = await transaction.ReadClockAsync(ct);
            var status = StatusAt(value.Status, value.ExpiresAt, now);
            if (status != ActorRecordedValueStatus.Recorded) return new ActorRecordedValuePayload(status, null);
            await transaction.AddRecordedValueReadAsync(key, subject, correlation, now, ct);
            return new(status, value.Payload);
        }, token);
    }

    public async ValueTask<bool> EraseRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision, int ordinal,
        CancellationToken token = default)
    {
        if (!FoundationRootCreator.IsGeneratedReference(actor.Id)) return false;
        var key = new RecordedValueKey(scope.Tenant, actor.Id, activityExecution, revision, ordinal);
        return await store.RunAsync(async (transaction, ct) =>
        {
            if (await transaction.HoldRecordedValueAsync(key, ct) is not { } value) return false;
            if (value.Payload is not null) await transaction.EraseRecordedValueAsync(key, ct);
            return true;
        }, token);
    }

    public async ValueTask<int> ExpireRecordedValuesAsync(BoundScope scope, CancellationToken token = default) =>
        await store.RunAsync(async (transaction, ct) =>
            await transaction.ExpireRecordedValuesAsync(scope.Tenant, await transaction.ReadClockAsync(ct), ExpiryBatch, ct), token);

    // The payload may still be there. It goes with the next batch.
    private static ActorRecordedValueStatus StatusAt(ActorRecordedValueStatus stored, long? expiresAt, long now) =>
        expiresAt <= now ? ActorRecordedValueStatus.Expired : stored;
}
