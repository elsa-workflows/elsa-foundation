using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using MinimalEndpoints;

namespace Elsa.Foundation.Identity.Authorization;

/// <summary>
/// Refuses a caller whose identity names no tenant with 403, before the request is read. An endpoint that carries it
/// reads the tenant with <see cref="TenantPrincipalExtensions.RequireTenantId"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequireTenantAttribute : Attribute, IAuthorizationRequirementData, IEndpointConventionAttribute
{
    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new TenantRequirement()];

    public void Apply(IEndpointConventionBuilder builder) => builder.WithMetadata(this);

    // ASP.NET Core runs a requirement that is its own handler without a service registration.
    private sealed class TenantRequirement : AuthorizationHandler<TenantRequirement>, IAuthorizationRequirement
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantRequirement requirement)
        {
            if (context.User.FindTenantId() is not null)
                context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }
}
