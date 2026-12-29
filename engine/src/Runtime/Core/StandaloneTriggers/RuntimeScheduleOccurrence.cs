using System.Text.Json.Serialization;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.StandaloneTriggers;

/// <summary>An occurrence offered by the owned schedule actor against an exact published workflow.</summary>
internal sealed record RuntimeScheduleOccurrence(
    TriggerScope Scope,
    string ScheduleKey,
    string ScheduleReference,
    string SlotName,
    string ActivationId,
    long PublicationRevision,
    long ArmGeneration,
    string TimerDeliveryId,
    DateTimeOffset Due,
    DateTimeOffset AcceptBefore,
    WorkflowExecutableIdentity Executable,
    string TriggerNode,
    string PinnedStart)
{
    public const string ReservationType = "engine-schedule-publication-v1";

    public static string ReservationKey(string scheduleKey) => WorkflowTriggerBinding.BuildId(ReservationType, scheduleKey, "owner");

    /// <summary>When accepted by a successor, the immutable original offer that owns the timer identity.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeScheduleOccurrenceOrigin? Origin { get; init; }

    public string Id => RuntimeDeliveryFingerprint.Compute("elsa.runtime.engine-schedule-occurrence.v1",
        new { Scope = Origin is { } origin ? Scope with { TenantId = origin.TenantId } : Scope, ScheduleReference, ArmGeneration, TimerDeliveryId });
}

/// <summary>A hash-only link to the original offer, retained even after physical retirement.</summary>
internal sealed record RuntimeScheduleOccurrenceOrigin(string? TenantId, string Fingerprint);

/// <summary>Commits a schedule occurrence and its retained executable under the same publication transaction boundary.</summary>
internal interface IRuntimeScheduleOccurrenceStore
{
    /// <param name="occurrence">The authenticated offer.</param>
    /// <param name="readScheduleClock">The bound workflow engine clock that issued the due time and deadline.</param>
    /// <param name="cancellationToken">Cancellation for the current attempt.</param>
    /// <returns>True when the exact occurrence was accepted or is an immutable replay. False when authority has moved or expired.</returns>
    ValueTask<bool> TryAcceptAsync(RuntimeScheduleOccurrence occurrence,
        Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default);

    /// <summary>Decides the original occurrence within a separately fenced job deadline.</summary>
    /// <remarks>Replays retain the original occurrence bytes, including their first attempt's deadline.</remarks>
    async ValueTask<RuntimeScheduleAttemptOutcome> TryAcceptAttemptAsync(RuntimeScheduleOccurrence occurrence,
        DateTimeOffset attemptDeadline, Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default)
    {
        if (attemptDeadline != occurrence.AcceptBefore)
            throw new NotSupportedException("The Runtime provider does not support renewed schedule attempts.");
        // The predecessor contract cannot distinguish an expired attempt from displaced authority.
        return await TryAcceptAsync(occurrence, readScheduleClock, cancellationToken)
            ? RuntimeScheduleAttemptOutcome.Accepted
            : RuntimeScheduleAttemptOutcome.Retry;
    }

    /// <summary>Decides an occurrence whose selected Native start carries the exact canonical material identity.</summary>
    ValueTask<RuntimeScheduleAttemptOutcome> TryAcceptSelectedAttemptAsync(RuntimeScheduleOccurrence occurrence,
        WorkflowExecutableIdentity material, DateTimeOffset attemptDeadline,
        Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default) =>
        material == occurrence.Executable ? TryAcceptAttemptAsync(occurrence, attemptDeadline, readScheduleClock, cancellationToken) :
            throw new NotSupportedException("The Runtime provider does not support distinct scheduled source and material identities.");

    /// <summary>Decides the same timer under a currently authorized successor publication.</summary>
    ValueTask<RuntimeScheduleAttemptOutcome> TryHandoffAttemptAsync(RuntimeScheduleOccurrence origin,
        RuntimeScheduleOccurrence successor, string continuity, DateTimeOffset attemptDeadline,
        Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The Runtime provider does not support schedule publication handoff.");

    /// <summary>Decides a carried timer using the successor's exact canonical material identity.</summary>
    ValueTask<RuntimeScheduleAttemptOutcome> TryHandoffSelectedAttemptAsync(RuntimeScheduleOccurrence origin,
        RuntimeScheduleOccurrence successor, WorkflowExecutableIdentity material, string continuity, DateTimeOffset attemptDeadline,
        Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default) =>
        material == successor.Executable ? TryHandoffAttemptAsync(origin, successor, continuity, attemptDeadline, readScheduleClock, cancellationToken) :
            throw new NotSupportedException("The Runtime provider does not support distinct scheduled source and material identities.");
}

/// <summary>Whether a managed schedule attempt resolved its immutable occurrence.</summary>
internal enum RuntimeScheduleAttemptOutcome
{
    /// <summary>The window expired or the provider could not settle the original occurrence.</summary>
    Retry,
    /// <summary>The original occurrence committed or replayed its exact receipt.</summary>
    Accepted,
    /// <summary>The original occurrence no longer owns its selected publication.</summary>
    Refused
}

/// <summary>A seek position within one pass over the pending occurrences of a bound tenant.</summary>
internal sealed record RuntimeScheduleOccurrenceCursor(long AcceptedAtUtcTicks, string Id);

/// <summary>A persisted admission and its position in delivery order.</summary>
internal sealed record RuntimeScheduleOccurrenceDelivery(RuntimeScheduleOccurrence Occurrence, RuntimeScheduleOccurrenceCursor Cursor);

/// <summary>Relays immutable accepted occurrences to the workflow engine.</summary>
internal interface IRuntimeScheduleOccurrenceDeliveryStore
{
    /// <summary>Reads a page of pending admissions. Begin every new scan with a null cursor.</summary>
    /// <remarks>Commit order can differ from admission time, so rows published behind an in-flight cursor appear on the next scan.</remarks>
    ValueTask<IReadOnlyList<RuntimeScheduleOccurrenceDelivery>> ListPendingAsync(TriggerScope scope,
        RuntimeScheduleOccurrenceCursor? after, int limit, CancellationToken cancellationToken = default);

    /// <summary>Reads the inclusive end of a delivery pass, or null when there are no pending admissions.</summary>
    ValueTask<RuntimeScheduleOccurrenceCursor?> ReadPendingTailAsync(TriggerScope scope,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Reads a page of pending admissions through the end captured at the start of this pass.</summary>
    ValueTask<IReadOnlyList<RuntimeScheduleOccurrenceDelivery>> ListPendingAsync(TriggerScope scope,
        RuntimeScheduleOccurrenceCursor? after, RuntimeScheduleOccurrenceCursor through, int limit,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    ValueTask MarkMaterializedAsync(RuntimeScheduleOccurrence occurrence, string actorReference, CancellationToken cancellationToken = default);

    /// <summary>
    /// Settles an accepted occurrence that starts no run. Its executable is released, and a repeated delivery is still recognized.
    /// </summary>
    /// <returns>False when the occurrence was settled already, by a run or by another host.</returns>
    ValueTask<bool> SkipAsync(RuntimeScheduleOccurrence occurrence, CancellationToken cancellationToken = default);
}
