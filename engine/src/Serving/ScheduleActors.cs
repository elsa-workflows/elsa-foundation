using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>
/// How the engine coordinator reaches the schedule actors of the recurring start triggers it serves.
/// A failure throws, which fails the step that called it.
/// </summary>
internal interface IScheduleActors
{
    /// <summary>Whether the implementation requires the host to own each schedule at the publication transaction boundary.</summary>
    bool RequiresPublicationClaims => false;

    /// <summary>Creates the trigger's schedule actor, or applies <paramref name="revision"/> to it.</summary>
    ValueTask SetAsync(string key, long revision, RecurringSchedule schedule, string startKey, CancellationToken cancellationToken = default);

    /// <summary>Disarms the trigger's schedule at <paramref name="revision"/>.</summary>
    ValueTask StopAsync(string key, long revision, CancellationToken cancellationToken = default);
}

/// <summary>Selects the Runtime publication transaction as the source of schedule controls.
/// The shell's reconciler applies the committed controls to the managed workflow engine schedule owner.
/// </summary>
internal sealed class RuntimeManagedScheduleActors : IScheduleActors
{
    public bool RequiresPublicationClaims => true;

    public ValueTask SetAsync(string key, long revision, RecurringSchedule schedule, string startKey,
        CancellationToken cancellationToken = default) => RejectDirectControl();

    public ValueTask StopAsync(string key, long revision, CancellationToken cancellationToken = default) => RejectDirectControl();

    private static ValueTask RejectDirectControl() => ValueTask.FromException(
        new InvalidOperationException("Managed schedule controls must come from the Runtime publication transaction."));
}
