namespace Elsa.Workflows.Engine.Core.WorkloadClasses;

/// <summary>
/// Names the workload class of a start: which of the host's classes runs the workflow, together with every workflow that it starts itself.
/// </summary>
/// <remarks>
/// A host has exactly one, and asks it only when the host has workload classes. The one that Elsa brings follows the host's settings.
/// An application registers its own in its place, for example to go by how its workflows are named. A second registration stops the
/// host from starting.
/// <para>
/// Every start waits for the answer, and one start can ask more than once. So an implementation answers from memory, and gives the
/// same start the same answer on every host.
/// </para>
/// </remarks>
public interface IWorkloadClassifier
{
    /// <summary>The name of the class, or null for ordinary work. A name that the host has no class for also means ordinary work.</summary>
    string? Classify(WorkloadStart start);
}

/// <summary>What a workload class can depend on.</summary>
/// <param name="DefinitionId">The workflow definition.</param>
/// <param name="TriggerType">
/// The activity type of the trigger in the workflow that starts it, such as <c>Elsa.Cron</c>. Null when something else starts it: its name,
/// another workflow, or a standalone trigger. Also null while this host has not loaded the workflow.
/// </param>
public sealed record WorkloadStart(string DefinitionId, string? TriggerType);
