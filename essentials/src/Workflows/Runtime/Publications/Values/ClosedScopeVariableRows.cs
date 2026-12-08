using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;

namespace Elsa.Workflows.Runtime.Services.Values;

/// <summary>
/// Spec 1221 T003 (ADR 0048 D-9: frames and rows follow one set of rules): the versioned view of a closed scope's
/// variable rows that a capture into a row needs. The read frame is the one a body node reads the rows through, so a
/// capture is judged against the same versions its read set recorded. It also holds the one row write every writer of a
/// body variable shares (spec 1241's step session, spec 1244's body Set intrinsic): re-encode the value into the stored
/// row, then judge it by the commit rule.
/// </summary>
public static class ClosedScopeVariableRows
{
    /// <summary>The read frame of <paramref name="boundary"/>'s variable rows, with the versions they carry.</summary>
    public static VariableFrameState ReadFrame(ActivityExecutionState boundary, IEnumerable<DurableValueState> rows) =>
        RuntimeClosedScope.CreateFrame(boundary, rows);

    /// <summary><paramref name="row"/> carrying <paramref name="version"/> (its version, digest and writer).</summary>
    public static DurableValueState WithVersion(DurableValueState row, VariableVersion version, bool hidesValue = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(version);
        return new DurableValueState(
            row.DurableValueId,
            row.WorkflowExecutionId,
            row.ValueId,
            row.Type,
            row.Lifecycle,
            row.Storage,
            row.InlineValue,
            row.ExternalReference,
            row.SourceActivityExecutionId,
            row.CapturedAt,
            RuntimeClosedScope.WithRowVersion(row.Metadata, version, hidesValue));
    }

    /// <summary>
    /// <paramref name="stored"/> holding <paramref name="value"/>: the row keeps what it was seeded with (declared name,
    /// storage driver, protection minimum); the value is re-encoded by the row's own driver, and the version metadata is
    /// dropped for <see cref="Judge"/> to set again.
    /// </summary>
    public static async ValueTask<DurableValueState> EncodeAsync(
        IRuntimeDurableValueStorageDriverRegistry storageDrivers,
        DurableValueState stored,
        ValueEnvelope value,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(storageDrivers);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(value);
        var driverKey = stored.Metadata.TryGetValue(RuntimeMetadataKeys.StorageDriverKey, out var key) ? key : WellKnownRuntimeDurableValueStorageDrivers.Json;
        object? clrValue = value.Presence == ValuePresence.Present ? value.InlineValue : null;
        var encoding = await storageDrivers.GetRequired(driverKey).EncodeAsync(clrValue, stored.Type, cancellationToken);
        var metadata = stored.Metadata
            .Where(item => item.Key is not (RuntimeMetadataKeys.RowVariableVersion or RuntimeMetadataKeys.RowVariableDigest or RuntimeMetadataKeys.RowVariableWriter))
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        return new DurableValueState(
            stored.DurableValueId,
            stored.WorkflowExecutionId,
            stored.ValueId,
            stored.Type,
            stored.Lifecycle,
            encoding.Storage,
            encoding.InlineValue,
            encoding.ExternalReference,
            stored.SourceActivityExecutionId,
            occurredAt,
            RuntimeModelMetadata.Snapshot(metadata));
    }

    /// <summary>
    /// Judges <paramref name="written"/>, the new state of one of <paramref name="boundary"/>'s variable rows, against
    /// <paramref name="current"/>, the row as the committing writer sees it (null when it was never stored). Destination
    /// minima survive later writes, and overwritten history keeps the old value's own protection. A row has no frame
    /// revision: a record's commit order is the version its write produced. On a <c>Fault</c> lost update the record
    /// carries the rejected value and <c>Versioned</c> is null; a write of the stored value changes
    /// nothing (C4), so it keeps the version and leaves no record.
    /// </summary>
    public static (RuntimeStateChange<DurableValueState> Row, VariableWriteRecord? Record, DurableValueState? Versioned) Judge(
        ActivityExecutionState boundary,
        DurableValueState? current,
        DurableValueState written,
        VariableWriteBase? writeBase,
        LostUpdateMode mode,
        VariableWriter writer,
        ValueProtectionPolicy writtenPolicy,
        DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(boundary);
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(writer);

        var key = written.Metadata[RuntimeMetadataKeys.BoundaryReferenceKey];
        var frame = ReadFrame(boundary, current is null ? [] : [current]);
        // A variable the scope never stored reads as null at version 0, as an undeclared frame value would.
        var policy = frame.Values.TryGetValue(key, out var stored)
            ? ValuePolicyCombiner.Combine(writtenPolicy, stored.Policy, $"Graph variable '{key}'") : writtenPolicy;
        written = DurableValuePolicies.ApplyMinimum(written, policy, $"Graph variable '{key}'");
        var value = RuntimeInputBindingStateProjection.ProjectBoundaryEnvelopes([written], boundary.InvocationId, ActivityExecutionScopeValues.VariableRole)[key];
        var previous = stored ?? ValueEnvelope.Null(value.Type, policy);
        var hidesValue = policy.HidesValue();
        frame = new VariableFrameState(frame.FrameId, frame.ScopeId, frame.ActivationId, frame.ParentFrameId, frame.Kind,
            new Dictionary<string, ValueEnvelope>(frame.Values, StringComparer.Ordinal) { [key] = previous },
            frame.Revision, frame.Status, frame.Versions);
        var write = frame.Commit(key, value, frame.Revision, writeBase, mode, writer);
        // Whether the value is hidden comes from the combined destination policy.
        var record = VariableWriteRecord.From(frame, write, key, writer, occurredAt);
        record = new VariableWriteRecord(record.ScopeId, record.VariableKey, record.Writer, record.Outcome, record.BaseVersion,
            record.CurrentVersion, record.NewVersion, record.NewVersion, record.OccurredAt, record.OverwrittenWriter, record.OverwrittenValue)
        {
            CommitSequence = record.CommitSequence,
            FrameId = record.FrameId,
            Digest = hidesValue ? null : record.Digest
        };
        var change = new RuntimeStateChange<DurableValueState>(written.DurableValueId, RuntimeStateChangeOperation.Upsert, written, written.Metadata);
        if (write.Decision.Outcome == VariableCommitOutcome.LostUpdateFault)
            return (change, record with { RejectedValue = value }, null);

        var versioned = WithVersion(written, write.Frame.VersionOf(key), hidesValue);
        return (change with { State = versioned, Metadata = versioned.Metadata },
            VariableWriteRecord.IsRecorded(write.Decision) ? record : null, versioned);
    }

}
