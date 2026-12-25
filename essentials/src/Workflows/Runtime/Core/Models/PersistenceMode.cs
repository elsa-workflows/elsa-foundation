using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// When a run's state is committed to the durable store, and therefore how much work a crash costs.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PersistenceMode>))]
public enum PersistenceMode
{
    /// <summary>
    /// Holds an activity's checkpoints in memory and commits them together, once per activity. After a crash the run
    /// resumes at the last completed activity.
    /// </summary>
    Durable,

    /// <summary>
    /// Folds checkpoints in memory and commits on suspension, fault, completion, before an activity that is not safe to
    /// repeat, at the end of each execution pass and after a bounded amount of work. After a crash the activities since the last commit run again. The default when
    /// neither the workflow nor the host chooses a mode.
    /// </summary>
    Balanced,

    /// <summary>
    /// Keeps the run in memory. A run that ends without running an activity in the background, starting a child workflow,
    /// publishing or waiting for an event, or waiting longer than a short time leaves no record, and a crash loses it. A run that does any of these is committed from then on.
    /// A run that faults is saved without its values. A Test Run that ends is recorded, so its result can be shown.
    /// </summary>
    Ephemeral
}
