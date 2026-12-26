using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Activities.Design.Api.Contracts;

/// <summary>
/// Tells the authoring endpoints who the current actor is and what that actor may do. A host replaces it when these
/// decisions do not come from the permissions of the request principal.
/// </summary>
[ReplacementContract]
public interface IActivityAuthoringContextAsync
{
    string? TenantId { get; }

    string ActorId { get; }

    ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default);

    ValueTask<bool> CanAuthorProviderAsync(string providerKey, CancellationToken cancellationToken = default);

    ValueTask<bool> CanReadProviderPayloadAsync(string providerKey, CancellationToken cancellationToken = default);

    ValueTask<bool> CanManageActivityDefinitionsAsync(CancellationToken cancellationToken = default);
}
