using System.Reflection;

namespace Elsa.Activities;

/// <summary>
/// Fixes the key of an activity, so that its class can be renamed or moved, and declares designer metadata. A class without
/// it is named after its assembly and itself, see <see cref="KeyOf"/>. Reconciliation copies a valid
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

    /// <summary>
    /// The key an activity class is registered with: the one it declares, else the first part of its assembly's name and
    /// the class name, such as <c>Acme.SendInvoice</c> for <c>SendInvoice</c> in <c>Acme.Billing.dll</c>.
    /// </summary>
    public static string KeyOf(Type activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return activity.GetCustomAttribute<ActivityAttribute>(inherit: false)?.Type
            ?? ActivityKeyConvention.KeyOf(activity.Assembly.GetName().Name ?? "", activity.Name);
    }
}
