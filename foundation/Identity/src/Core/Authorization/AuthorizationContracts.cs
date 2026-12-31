using System.Security.Claims;

namespace Elsa.Foundation.Identity.Core.Authorization;

public interface IPermissionCatalog
{
    IReadOnlyCollection<Permission> List();

    Permission? Find(string key);
}

/// <summary>
/// Additive contribution seam for the permission catalog. A feature that owns a host-control (or any
/// other) surface contributes its permissions through this interface instead of hard-coding them into
/// the identity domain. Contributors are aggregated by <c>CompositePermissionCatalog</c>
/// (<c>Elsa.Foundation.Identity</c>).
/// Register with <c>services.TryAddEnumerable(ServiceDescriptor.Singleton&lt;IPermissionContributor, MyContributor&gt;())</c>.
/// </summary>
public interface IPermissionContributor
{
    /// <summary>
    /// Gets the stable owner identifier for permissions supplied by this contributor.
    /// Existing contributors remain source-compatible; the implementation type is the
    /// deterministic fallback when a contributor does not provide an explicit owner.
    /// </summary>
    string OwnerId => GetType().FullName ?? GetType().Name;

    /// <summary>
    /// Gets the fully qualified implementation type used for provenance diagnostics.
    /// </summary>
    string ContributorType => GetType().FullName ?? GetType().Name;

    IEnumerable<Permission> Contribute();
}

public interface IPermissionEvaluator
{
    ValueTask<PermissionEvaluationResult> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default);
}

/// <summary>
/// Executes one canonical permission decision for request-internal callers that do not enter
/// ASP.NET Core's endpoint authorization middleware. Implementations apply the same normalized
/// principal validation, resource-handler precedence, catalog-backed evaluator, and cancellation
/// semantics as the endpoint policy handlers.
/// </summary>
[ReplacementContract]
public interface IPermissionAuthorizationService
{
    ValueTask<PermissionEvaluationResult> AuthorizeAsync(
        PermissionEvaluationContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Re-evaluates one permission for a persisted subject from the identity provider's current state,
/// for deferred work that has no incoming principal. It never trusts a saved permission snapshot.
/// The default refuses as <see cref="CurrentSubjectPermissionStatus.Unsupported"/>; only a provider
/// that owns the subject's current users, memberships and roles replaces it. A store read failure
/// propagates so callers can keep their work owed instead of treating it as a denial.
/// </summary>
[ReplacementContract]
public interface ICurrentSubjectPermissionAuthorizer
{
    ValueTask<CurrentSubjectPermissionResult> AuthorizeAsync(
        CurrentSubjectPermissionRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record CurrentSubjectPermissionRequest(string TenantId, string SubjectId, string Permission, object? Resource = null)
{
    /// <summary>
    /// Roles of the session that asks, for a check during its own request. Leave it out for later work, and where the
    /// answer must hold without that session.
    /// </summary>
    public IReadOnlyCollection<string> SessionRoleIds { get; init; } = [];
}

public enum CurrentSubjectPermissionStatus
{
    Granted,
    Denied,
    Unsupported
}

public sealed record CurrentSubjectPermissionResult(CurrentSubjectPermissionStatus Status, string? Failure = null)
{
    public static CurrentSubjectPermissionResult Granted { get; } = new(CurrentSubjectPermissionStatus.Granted);

    public static CurrentSubjectPermissionResult Denied(string failure) => new(CurrentSubjectPermissionStatus.Denied, failure);

    public static CurrentSubjectPermissionResult Unsupported(string failure) => new(CurrentSubjectPermissionStatus.Unsupported, failure);
}

public interface IPermissionResourceHandler
{
    /// <summary>
    /// Return false only when this handler cannot hide individual items for the requested permission.
    /// Collection queries use this declaration to decide whether they need a visibility filter.
    /// The normal permission check still runs. Compare keys using <see cref="PermissionKey.Normalize"/>.
    /// </summary>
    bool MayRestrictIndividualResources(string permission) => true;

    ValueTask<PermissionEvaluationResult?> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default);
}

public interface IPermissionPolicyNameFormatter
{
    string Format(string permission);

    bool TryParse(string policyName, out string permission);
}

public interface IClaimsNormalizer
{
    ValueTask<ClaimsNormalizationResult> NormalizeAsync(ClaimsNormalizationContext context, CancellationToken cancellationToken = default);
}

public interface IClaimMappingRuleEvaluator
{
    bool Matches(ClaimsPrincipal principal, ClaimMappingRule rule);
}

[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class ReplacementContractAttribute : Attribute
{
}

/// <summary>
/// One catalog entry. <see cref="Key"/> is a concrete <c>{resource}:{verb}</c> permission (see <see cref="PermissionKey"/>).
/// The catalog carries no implications: the evaluator's one rule is that <c>manage</c> on a resource satisfies
/// <c>read</c> on the same resource.
/// </summary>
public sealed record Permission(string Key, string DisplayName, string Category, string Description)
{
    /// <summary>
    /// Stable module or feature owner. These are intentionally non-positional so adding
    /// provenance does not break existing Permission constructors or deconstruction.
    /// </summary>
    public string OwnerId { get; init; } = string.Empty;

    /// <summary>
    /// Fully qualified contributor implementation type that supplied this definition.
    /// </summary>
    public string ContributorType { get; init; } = string.Empty;
}

public sealed record PermissionEvaluationContext(ClaimsPrincipal Principal, string Permission, string? TenantId = null, object? Resource = null)
{
    public CancellationToken CancellationToken { get; init; }
}

public sealed record PermissionEvaluationResult(bool Succeeded, string? Failure = null)
{
    public static PermissionEvaluationResult Success { get; } = new(true);

    public static PermissionEvaluationResult Denied(string? failure = null) => new(false, failure);
}

public sealed record ClaimMappingRule(
    string Id,
    string TenantId,
    string Provider,
    string MatchClaimType,
    string MatchValue,
    IReadOnlySet<string> GrantRoles,
    IReadOnlySet<string> GrantPermissions,
    int Order,
    bool StopOnMatch);

public sealed record ClaimsNormalizationContext(
    ClaimsPrincipal Principal,
    string TenantId,
    string Provider,
    IReadOnlyCollection<ClaimMappingRule> MappingRules,
    string AuthenticationType = "Elsa.Foundation.Identity");

public sealed record ClaimsNormalizationResult(ClaimsPrincipal Principal, IReadOnlySet<string> Roles, IReadOnlySet<string> Permissions);

public static class IdentityClaimTypes
{
    public const string Normalized = "elsa.identity.normalized";

    /// <summary>
    /// The Elsa user ID of the subject, set by the projection that owns the persisted user record. Unlike
    /// <c>NameIdentifier</c> or <c>sub</c>, it never carries an external provider's subject, so deferred work that
    /// binds an actor (for example a review decision) uses it.
    /// </summary>
    public const string UserId = "elsa.identity.user_id";

    public const string TenantId = "elsa.identity.tenant_id";

    public const string Provider = "elsa.identity.provider";

    /// <summary>
    /// On a first-party token issued to a subject that is no Elsa user: the provider that authenticated that subject,
    /// which with the tenant scopes the <c>TokenSubject</c> the token is stored under. <see cref="Provider"/> on such a
    /// token names the issuing module instead. Stripped from incoming external principals like every internal claim.
    /// </summary>
    public const string SubjectProvider = "elsa.identity.subject_provider";

    public const string Role = "elsa.identity.role";

    public const string Permission = "elsa.identity.permission";
    public const string SubjectIssuer = "elsa.identity.subject_issuer";
    public const string ExternalSubject = "elsa.identity.external_subject";
    public const string TokenSubjectKey = "elsa.identity.token_subject";
    public const string SessionId = "elsa.identity.session_id";
    /// <summary>
    /// A role that holds for this session and isn't saved on the user. A check against the stored user doesn't see it
    /// unless the caller passes it along. Stripped from incoming external principals like every internal claim.
    /// </summary>
    public const string SessionRole = "elsa.identity.session_role";
}

public static class DefaultIdentityPermissionKeys
{
    public const string IdentityUsersRead = "identity/users:read";

    public const string IdentityUsersManage = "identity/users:manage";

    public const string IdentityRolesRead = "identity/roles:read";

    public const string IdentityRolesManage = "identity/roles:manage";

    public const string IdentityPermissionsRead = "identity/permissions:read";

    public const string IdentityApplicationsRead = "identity/applications:read";

    public const string IdentityApplicationsManage = "identity/applications:manage";

    public const string IdentityProvidersRead = "identity/providers:read";

    public const string IdentityProvidersManage = "identity/providers:manage";

    public const string IdentityCredentialsManage = "identity/credentials:manage";
    public const string IdentitySessionsRead = "identity/sessions:read";
    public const string IdentitySessionsManage = "identity/sessions:manage";
    public const string IdentityLinksRead = "identity/links:read";
    public const string IdentityLinksManage = "identity/links:manage";
}
