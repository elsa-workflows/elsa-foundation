using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.PacedCalls.Api;

internal static class PacedCallsPermissions
{
    public const string Read = "paced-calls:read";
    public const string Manage = "paced-calls:manage";
}

internal sealed class PacedCallsPermissionContributor : IPermissionContributor
{
    public string OwnerId => PacedCallsApi.OwnerId;

    public IEnumerable<Permission> Contribute() =>
    [
        new(PacedCallsPermissions.Read, "Read paced calls", "Paced calls", "See the external endpoints and the calls that wait for them."),
        new(PacedCallsPermissions.Manage, "Manage paced calls", "Paced calls", "Pause and resume an external endpoint, and retry or reject a waiting call.")
    ];
}
