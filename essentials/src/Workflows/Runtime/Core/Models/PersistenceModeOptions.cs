namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// The host's persistence-mode settings. <see cref="Mode"/> applies to every workflow that does not choose its own
/// mode. <see cref="RecordCompletion"/> is read by Ephemeral only.
/// </summary>
public sealed class PersistenceModeOptions
{
    /// <summary>The mode a run uses when its workflow does not choose one.</summary>
    public PersistenceMode Mode { get; set; } = PersistenceMode.Balanced;

    /// <summary>
    /// Whether an Ephemeral run that completes without ever having been committed writes a completion record. When off,
    /// such a run leaves no workflow, activity, inspection or value rows, and its queued start is removed. A run that
    /// already has a record (for example it suspended, faulted, recorded an incident, dispatched a child or ran an
    /// activity that is not safe to repeat) always gets its completion committed. Has no effect on Durable or Balanced.
    /// Default is on.
    /// </summary>
    public bool RecordCompletion { get; set; } = true;
}
