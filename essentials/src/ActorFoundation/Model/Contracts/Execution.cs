using Kernel.Foundation.Contracts;

namespace Kernel.Model.Contracts;

/// <param name="Workflow">The workflow the model runs: on a publishing host, the published artifact.</param>
/// <param name="Definition">
/// The definition that workflow is a version of, which instance reads select by (the <c>definition</c> label), when it is
/// not the workflow itself.
/// </param>
public sealed record WorkflowStart(
    string Model,
    string Workflow,
    string? Input = null,
    bool Ephemeral = false,
    History History = History.Full,
    string? Definition = null)
{
    /// <summary>The optional opaque executable identity selected by the publishing host for this start.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutableSelection { get; init; }
}

/// <summary>The workflow model and its versioned state format.</summary>
public interface IExecutionModel
{
    string Key { get; }
    Type StateType { get; }
    int StateVersion { get; }
    /// <summary>The format needed by this checkpoint, bounded by the model's maximum readable version.</summary>
    int CheckpointVersion(object state) => StateVersion;
    object CreateState(WorkflowStart start);
    object UpgradeState(string state, int fromVersion);
    ValueTask TurnAsync(ITurn turn, CancellationToken cancellationToken);
    ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken);
    RestorePlan RestoreWaits(InstanceInfo instance, object state);
    long TerminalGrowth(InstanceInfo instance, object state);
}

/// <summary>Model-owned terminal metadata and deletion protection.</summary>
public interface IModelMetadata
{
    /// <summary>Whether the model still takes this message after the workflow ended. Most models take none.</summary>
    bool HandlesMetadata(Message message) => false;
    ValueTask MetadataAsync(ITurn turn, ActorStatus status, long? endedAt, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"{GetType().Name} takes messages after the workflow ended but does not handle them.");
    void TerminateMetadata(object state);
    bool ProtectsDeletion(object state, long? endedAt, long now);
}

/// <summary>Model-owned confirmation of immutable external obligations before terminal deletion.</summary>
public interface IModelTerminalDeletionGuard
{
    bool HasExternalDeletionGuard { get; }
    ValueTask<bool> ProtectsTerminalDeletionAsync(ActorHeader header, object state, long now, CancellationToken cancellationToken);
}

/// <summary>Validates a definition change that preserves existing waits and prepares model-owned state when required.</summary>
public interface ISimpleModelMigration
{
    /// <returns>A value-free refusal code, or null when the checkpoint is compatible.</returns>
    string? ValidateMigration(InstanceInfo source, object state, string target);

    /// <summary>Saves the validated target's executable identity with the migrated checkpoint when the source selects one.</summary>
    /// <returns>A value-free refusal code, or null when the checkpoint is compatible.</returns>
    string? ValidateMigration(InstanceInfo source, object state, string target, out string? targetExecutableSelection)
    {
        targetExecutableSelection = null;
        return source.ExecutableSelection is null ? ValidateMigration(source, state, target) : "DefinitionUnavailable";
    }

    /// <summary>Prepares optional model-owned state for the target without changing the source checkpoint or its waits.</summary>
    string? PrepareMigration(InstanceInfo source, object state, string target, out string? targetExecutableSelection,
        out object? preparedState)
    {
        preparedState = null;
        return ValidateMigration(source, state, target, out targetExecutableSelection);
    }
}
