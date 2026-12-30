using Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Core;

/// <summary>The immutable delivery identity of a schedule occurrence already accepted by its publication authority.</summary>
public sealed record AcceptedScheduleOccurrence(string DefinitionId, string ScheduleKey, ActorRef Schedule, long ArmGeneration,
    string TimerDeliveryId, long DueAtUnixMilliseconds)
{
    /// <summary>
    /// The partition group that <see cref="IScheduleOccurrenceAdmissions.SelectGroup"/> gave when the occurrence was accepted. Its authority
    /// stores it: with another group the same occurrence would start a second workflow.
    /// </summary>
    public int Group { get; init; }
}

/// <summary>Host-bound admission and retirement proof for a previously accepted occurrence.</summary>
public interface IScheduleOccurrenceAdmissions
{
    /// <summary>The partition group in which an occurrence that is accepted now starts <paramref name="workflow"/>.</summary>
    int SelectGroup(StartSpec workflow);

    /// <summary>Commits or replays the exact workflow birth, including a birth whose actor retired less than a week ago.</summary>
    ValueTask<Admission> AdmitAsync(AcceptedScheduleOccurrence occurrence, StartSpec workflow, CancellationToken cancellationToken = default);

    /// <summary>Whether the exact workflow birth and all of its descendants have durably retired.</summary>
    /// <remarks>
    /// Ask this only about a birth that <see cref="AdmitAsync"/> returned: one that is no longer stored reads as retired.
    /// A profile that cannot establish the complete proof returns false.
    /// </remarks>
    ValueTask<bool> ConfirmRetiredAsync(AcceptedScheduleOccurrence occurrence, StartSpec workflow, ActorRef actor,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
}
