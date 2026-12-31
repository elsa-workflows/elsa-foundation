using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Elsa.Foundation.Identity.ExternalAuthentication.SessionRoles;

namespace Elsa.Foundation.Identity.ExternalAuthentication;

public sealed class ExternalAuthenticationOptions
{
    /// <summary>Host-wide identity/administration tenant. Connections have no editable tenant field.</summary>
    public string TenantId { get; set; } = "default";
    /// <summary>Trusted public backend URL, including its path base. Never derived from incoming Host headers.</summary>
    public string? PublicBaseUrl { get; set; }
    public string CallbackPath { get; set; } = "/identity/external";
    public List<string> AllowedReturnUrlOrigins { get; set; } = [];
    public TimeSpan FlowLifetime { get; set; } = TimeSpan.FromMinutes(10);
    public TimeSpan PreviewResultLifetime { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan RecoveryEvidenceLifetime { get; set; } = TimeSpan.FromDays(1);
    /// <summary>Fallback local-account scan is bounded; the acting canonical administrator is checked first.</summary>
    public int RecoveryScanLimit { get; set; } = 1000;
    public bool AllowDatabaseManagement { get; set; }
    public bool AllowDeploymentOverrides { get; set; }
    public List<string> AllowedOverrideKeys { get; set; } = [];
    public List<string> AllowedRoleIds { get; set; } = [];
    public List<ConnectionRecord> Connections { get; set; } = [];
    /// <summary>Elsa roles that a sign-in through one of <see cref="Connections"/> brings for its session.</summary>
    public List<ExternalRoleMapping> RoleMappings { get; set; } = [];
    /// <summary>The longest session through a connection that has role mappings, after which the provider is asked again.</summary>
    public TimeSpan MappedSessionLifetime { get; set; } = TimeSpan.FromMinutes(30);
}
