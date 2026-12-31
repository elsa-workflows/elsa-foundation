using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Foundation.Identity.ExternalAuthentication.Core;

/// <summary>Elsa roles for one session. They are never saved on the user.</summary>
/// <param name="MaximumLifetime">Ends the session after this time, so that a role the provider takes back ends as well.</param>
public sealed record ExternalSessionRoles(IReadOnlyCollection<string> RoleIds, TimeSpan? MaximumLifetime = null)
{
    public static ExternalSessionRoles None { get; } = new([]);
}

/// <summary>Decides which Elsa roles a verified external sign-in brings for its session. The default follows <c>RoleMappings</c>.</summary>
[ReplacementContract]
public interface IExternalSessionRoleResolver
{
    ValueTask<ExternalSessionRoles> ResolveAsync(ExternalAdmissionContext context, CancellationToken cancellationToken = default);
}
