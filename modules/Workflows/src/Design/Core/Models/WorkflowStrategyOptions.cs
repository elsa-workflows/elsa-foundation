using System.Text.Json.Serialization;

namespace Elsa.Workflows.Design.Core.Models;

/// <summary>
/// Workflow strategy selections. Extension identities use durable aliases/references, never
/// assembly-qualified CLR type names.
/// </summary>
public sealed class WorkflowStrategyOptions
{
    /// <summary>Explicit, portable null and undefined policies, compiled into the executable.</summary>
    public WorkflowNullHandling? NullHandling { get; set; }

    /// <summary>What runs of the published workflow record of their values, or <see langword="null"/> to record none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkflowValueRecording? ValueRecording { get; set; }

    /// <summary>
    /// The alias of the activation strategy, such as <c>"Singleton"</c>, that decides which runs may be active at the same time,
    /// or <see langword="null"/> to start a run for every request.
    /// </summary>
    public string? ActivationStrategyType { get; set; }

    /// <summary>
    /// The exact incident strategy to use when a fault occurs, or <see langword="null"/> to inherit
    /// the publishing host's effective default.
    /// </summary>
    public Elsa.Primitives.Models.IncidentStrategyReference? IncidentStrategy { get; set; }

    /// <summary>
    /// The persistence mode this workflow's runs use, by name (<c>"Durable"</c>, <c>"Balanced"</c> or <c>"Ephemeral"</c>), or
    /// <see langword="null"/> to use the runtime host's default. Kept as a string so the authoring model does not
    /// depend on the runtime; publishing rejects a name it does not know. The mode is compiled into the executable and
    /// wins over the host default.
    /// </summary>
    public string? PersistenceMode { get; set; }
}
