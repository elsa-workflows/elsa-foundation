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

    /// <summary>
    /// The partition group of the workflow, chosen when the occurrence is accepted. The first acceptance decides, so that every host
    /// delivers the occurrence to the same place. It doesn't identify the occurrence: a later attempt may choose another.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Group { get; init; }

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
    /// <summary>Decides an offered occurrence within this attempt's deadline.</summary>
    /// <param name="occurrence">The authenticated offer.</param>
    /// <param name="material">
    /// The identity the offer's artifact is stored under, which the pinned start names. Only its artifact id and hash must equal
    /// those of the offer's executable.
    /// </param>
    /// <param name="attemptDeadline">The deadline of this attempt, never earlier than the offer's own.</param>
    /// <param name="readScheduleClock">The bound workflow engine clock that issued the due time and deadline.</param>
    /// <param name="cancellationToken">Cancellation for the current attempt.</param>
    /// <returns>
    /// Accepted when the occurrence is stored, now or by an earlier attempt. Refused when its publication no longer holds the
    /// slot. Retry when it is not due, its window has passed, or its publication cannot be fenced as live and serving.
    /// </returns>
    /// <remarks>A replay answers from the stored occurrence, which keeps the deadline of its first attempt.</remarks>
    ValueTask<RuntimeScheduleAttemptOutcome> TryAcceptAsync(RuntimeScheduleOccurrence occurrence, WorkflowExecutableIdentity material,
        DateTimeOffset attemptDeadline, Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock,
        CancellationToken cancellationToken = default);

    /// <summary>Decides the timer of <paramref name="origin"/> under the publication that replaced its own.</summary>
    /// <param name="origin">The offer that owns the timer.</param>
    /// <param name="successor">The same timer, offered by the publication that now holds the slot.</param>
    /// <param name="material">The identity the successor's artifact is stored under, which its pinned start names.</param>
    /// <param name="continuity">The stamp of the schedule's unbroken ownership, which the successor must still carry.</param>
    /// <param name="attemptDeadline">The deadline of this attempt, never earlier than the offer's own.</param>
    /// <param name="readScheduleClock">The bound workflow engine clock that issued the due time and deadline.</param>
    /// <param name="cancellationToken">Cancellation for the current attempt.</param>
    /// <returns>
    /// Accepted when the timer's occurrence is stored: under the successor now, or by any earlier attempt. Refused when the
    /// successor may not carry this timer. Retry when the slot has moved on from the successor, the timer is not due, its
    /// window has passed, or the successor's publication cannot be fenced as live and serving.
    /// </returns>
    ValueTask<RuntimeScheduleAttemptOutcome> TryHandoffAsync(RuntimeScheduleOccurrence origin, RuntimeScheduleOccurrence successor,
        WorkflowExecutableIdentity material, string continuity, DateTimeOffset attemptDeadline,
        Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default);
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
