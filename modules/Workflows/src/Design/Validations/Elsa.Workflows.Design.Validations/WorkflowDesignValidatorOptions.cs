namespace Elsa.Workflows.Design.Validations;

/// <summary>
/// Configurable options shared by validators that walk an activity tree. Bound via
/// <see cref="Microsoft.Extensions.Options.IOptions{T}"/>.
/// </summary>
public sealed class WorkflowDesignValidatorOptions
{
    /// <summary>
    /// Maximum depth the activity-tree walker will descend before stopping. Iterative DFS is
    /// used internally, so this is a safety net against cyclic / malformed Draft data rather
    /// than a guard on the .NET call stack. Default: 100.
    /// </summary>
    public int MaxRecursionDepth { get; set; } = 100;

    /// <summary>
    /// Whether a binding may read one member of an activity result (<c>ActivityResultMember</c>). On by default.
    /// While it is off such a binding is neither offered nor admitted, so nothing published can carry one. Turn it off
    /// while a runtime that cannot run member reads still shares this host's stores.
    /// </summary>
    public bool MemberReads { get; set; } = true;
}
