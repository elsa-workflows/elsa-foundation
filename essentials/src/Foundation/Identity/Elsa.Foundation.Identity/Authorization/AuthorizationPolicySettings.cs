using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;

namespace Elsa.Foundation.Identity.Authorization;

/// <summary>A named ASP.NET Core authorization policy in the settings of a host.</summary>
/// <remarks>It permits a signed-in caller that has one of the <see cref="Roles"/>, if there are any, and all the <see cref="Claims"/>.</remarks>
internal sealed class AuthorizationPolicySettings
{
    public string Name { get; set; } = "";
    public List<string> Roles { get; set; } = [];
    public List<RequiredClaimSettings> Claims { get; set; } = [];

    /// <exception cref="InvalidOperationException">The settings do not say who the policy permits.</exception>
    public static AuthorizationPolicySettings Read(IConfigurationSection section)
    {
        try
        {
            // By default .NET ignores what it cannot bind. A policy that lost a requirement that way permits more callers than its author wrote.
            var policy = section.Get<AuthorizationPolicySettings>(options => options.ErrorOnUnknownConfiguration = true) ?? new();
            policy.Validate();
            return policy;
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidOperationException($"The authorization policy in setting '{section.Path}' is not valid. {exception.Message}", exception);
        }
    }

    public void Build(AuthorizationPolicyBuilder policy)
    {
        policy.RequireAuthenticatedUser();
        if (Roles.Count > 0) policy.RequireRole(Roles);
        foreach (var claim in Claims) policy.RequireClaim(claim.Type, claim.Values);
    }

    private void Validate()
    {
        Require(!string.IsNullOrWhiteSpace(Name), "It has no Name.");
        Require(new PermissionPolicyCodec().Parse(Name).Status == PermissionPolicyParseStatus.NotPermission, $"The name '{Name}' is reserved for Elsa permissions.");
        Require(Roles.Count > 0 || Claims.Count > 0, "It requires no role and no claim.");
        Require(!Roles.Any(string.IsNullOrWhiteSpace), "It has an empty role.");
        foreach (var claim in Claims)
        {
            Require(!string.IsNullOrWhiteSpace(claim.Type), "It has a claim without a Type.");
            Require(claim.Values.Count > 0, $"It has no Values for claim '{claim.Type}'.");
            Require(!claim.Values.Any(string.IsNullOrWhiteSpace), $"It has an empty value for claim '{claim.Type}'.");
        }
    }

    private static void Require(bool condition, string problem)
    {
        if (!condition) throw new InvalidOperationException(problem);
    }
}

/// <summary>A claim that a caller must have, with one of the <see cref="Values"/>.</summary>
internal sealed class RequiredClaimSettings
{
    public string Type { get; set; } = "";
    public List<string> Values { get; set; } = [];
}
