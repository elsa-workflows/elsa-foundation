using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Ownership;

namespace Elsa.Foundation.Identity.Api.Models;

internal sealed record IdentityBootstrapResponse(
    OwnershipMode OwnershipMode,
    IReadOnlyCollection<IdentityProviderResponse> Providers);

internal sealed record IdentityProviderResponse(
    string Id,
    string Kind,
    string DisplayName,
    bool IsDefault,
    bool Enabled,
    AuthenticationChallengeMetadata? Challenge);

internal sealed record IdentityCapabilitiesResponse(
    OwnershipMode OwnershipMode,
    IReadOnlyCollection<IdentityProviderCapabilitiesResponse> Providers,
    IReadOnlyCollection<IdentityPermissionResponse> Permissions);

internal sealed record IdentityProviderCapabilitiesResponse(
    string Id,
    string Kind,
    string DisplayName,
    bool IsDefault,
    bool Enabled,
    EffectiveProviderCapabilities Capabilities);

/// <summary>
/// A single catalogued permission projected for clients, including feature-contributed host-control
/// permissions. The catalog carries no implications; the evaluator's one rule is that <c>manage</c> on a
/// resource satisfies <c>read</c> on the same resource.
/// </summary>
internal sealed record IdentityPermissionResponse(
    string Key,
    string DisplayName,
    string Category,
    string Description);

internal sealed record RefreshTokenRequest(string RefreshToken);

/// <summary>
/// The <c>GET /_elsa/identity/token</c> response. The Studio client reads <c>accessToken</c> (camelCase);
/// <c>expiresAt</c> is additive.
/// </summary>
internal sealed record AccessTokenResponse(string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken = null);
