using System.Globalization;
using CShells.Features;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Elsa.Foundation.Identity.ExternalAuthentication.SessionRoles;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Foundation.Identity.ExternalAuthentication;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.external-authentication")]
[ManifestFeatureCategory("Identity")]
[ManifestFeatureCategory("Security")]
[ShellFeature(name: "FoundationIdentityExternalAuthentication", DisplayName = "External authentication",
    Description = "Host-wide external identity connections with deployment ownership and opt-in managed overrides.")]
public class ExternalAuthenticationFeature : IShellFeature
{
    [ManifestSetting(DisplayName = "Identity tenant", Description = "Deployment-owned host identity and administration tenant; not a per-connection field.", Category = "Identity", DefaultValue = "default")]
    public string TenantId { get; set; } = "default";
    [ManifestSetting(DisplayName = "Public backend URL", Description = "Trusted public backend URL including its path base; used for provider callbacks.", Category = "Identity")]
    public string? PublicBaseUrl { get; set; }
    public string CallbackPath { get; set; } = "/identity/external";
    public List<string> AllowedReturnUrlOrigins { get; set; } = [];
    [ManifestSetting(DisplayName = "Allow database management", Description = "Opt in to managed connections using the selected provider-configuration store.", Category = "Identity", DefaultValue = "false")]
    public bool AllowDatabaseManagement { get; set; }
    [ManifestSetting(DisplayName = "Allow explicit deployment overrides", Description = "Permit authorized full Studio overrides; a same-key row never overrides automatically.", Category = "Security", DefaultValue = "false")]
    public bool AllowDeploymentOverrides { get; set; }
    public List<string> AllowedOverrideKeys { get; set; } = [];
    public List<string> AllowedRoleIds { get; set; } = [];
    public TimeSpan RecoveryEvidenceLifetime { get; set; } = TimeSpan.FromDays(1);
    public int RecoveryScanLimit { get; set; } = 1000;
    public List<ConnectionRecord> Connections { get; set; } = [];
    // Raw sections and text, because the binder of the shell silently drops what it cannot read. ConfigureServices refuses that.
    [ManifestSetting(DisplayName = "Role mappings", Description = "Elsa roles that a claim of the identity provider brings for one session. Each has a Connection, ClaimType, Value and RoleId. Nothing is saved on the user.", Category = "Security")]
    public List<IConfigurationSection> RoleMappings { get; set; } = [];
    [ManifestSetting(DisplayName = "Mapped session lifetime", Description = "The longest session through a connection that has role mappings.", Category = "Security", DefaultValue = "00:30:00")]
    public string MappedSessionLifetime { get; set; } = "00:30:00";

    public virtual void ConfigureServices(IServiceCollection services) => services.AddFoundationExternalAuthentication(options =>
    {
        options.TenantId = TenantId;
        options.PublicBaseUrl = PublicBaseUrl;
        options.CallbackPath = CallbackPath;
        options.AllowedReturnUrlOrigins = AllowedReturnUrlOrigins;
        options.AllowDatabaseManagement = AllowDatabaseManagement;
        options.AllowDeploymentOverrides = AllowDeploymentOverrides;
        options.AllowedOverrideKeys = AllowedOverrideKeys;
        options.AllowedRoleIds = AllowedRoleIds;
        options.RecoveryEvidenceLifetime = RecoveryEvidenceLifetime;
        options.RecoveryScanLimit = RecoveryScanLimit;
        options.Connections = Connections;
        options.RoleMappings = ExternalRoleMapping.Read(RoleMappings);
        options.MappedSessionLifetime = TimeSpan.TryParse(MappedSessionLifetime, CultureInfo.InvariantCulture, out var lifetime) ? lifetime
            : throw new InvalidOperationException("FoundationIdentityExternalAuthentication:MappedSessionLifetime must be a time, such as 00:30:00.");
    });
}
