namespace Elsa.Activities;

/// <summary>
/// Declares the stable key and designer metadata of an activity. Reconciliation copies a valid
/// <see cref="Icon"/> onto an <c>elsa.activity-icon</c> design facet so the authoring catalog can
/// expose it as <c>iconName</c>.
/// </summary>
/// <remarks>
/// Accepted <see cref="Icon"/> values:
/// <list type="bullet">
/// <item>A lucide export or kebab name (<c>Rocket</c>, <c>git-branch</c>).</item>
/// <item><c>asset:&lt;package&gt;/&lt;path&gt;</c> — a static web asset in the extension package.</item>
/// <item><c>ext:&lt;name&gt;</c> — a React icon registered on the Studio client via <c>registerActivityIcons</c>.</item>
/// </list>
/// An unknown, empty or unsafe value is ignored so the designer keeps its type/category fallback.
/// <see cref="Icon"/> is presentation only: the <c>elsa.activity-icon</c> facet is excluded from the
/// descriptor hash, so adding or changing it does not throw <c>ActivityVersionHashMismatchException</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class ActivityAttribute(string type) : Attribute
{
    /// <summary>The registered activity type key, independent of its CLR name.</summary>
    public string Type { get; } = type;

    /// <summary>
    /// Whether CLR reconciliation offers this type as a standalone catalog activity. Implementation
    /// activities can opt out while retaining runtime aliases and execution of existing artifacts.
    /// </summary>
    public bool IsDiscoverable { get; init; } = true;

    /// <summary>Opts an inline leaf into constructor-injected access to the running workflow's state.</summary>
    public bool AccessesWorkflowState { get; init; }

    /// <summary>The designer icon name. See the type remarks for the accepted forms.</summary>
    public string? Icon { get; init; }
}
