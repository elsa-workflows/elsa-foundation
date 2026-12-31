using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.AI.Api.Authorization;

/// <summary>Contributes the Assistant API's stable, module-owned permission vocabulary.</summary>
internal sealed class AssistantPermissionContributor : IPermissionContributor
{
    public string OwnerId => AssistantApi.OwnerId;

    public string ContributorType => typeof(AssistantPermissionContributor).FullName!;

    public IEnumerable<Permission> Contribute() =>
    [
        Permission(AssistantPermissionKeys.Use, "Use Assistant API", "Use assistant sessions, messages, feedback, and streams."),
        Permission(AssistantPermissionKeys.Proposals, "Manage assistant proposals", "Approve, deny, and execute assistant action proposals."),
        Permission(AssistantPermissionKeys.Audit, "Read assistant audit", "Read assistant audit events.")
    ];

    private Permission Permission(string key, string displayName, string description) =>
        new(key, displayName, "Assistant", description)
        {
            OwnerId = OwnerId,
            ContributorType = ContributorType
        };
}
