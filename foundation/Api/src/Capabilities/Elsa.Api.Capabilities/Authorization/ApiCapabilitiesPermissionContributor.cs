using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Api.Capabilities.Authorization;

internal sealed class ApiCapabilitiesPermissionContributor : IPermissionContributor
{
    public string OwnerId => "Elsa.Api.Capabilities";

    public IEnumerable<Permission> Contribute() =>
    [
        new(ApiCapabilitiesPermissions.Read, "Read API capabilities", "API capabilities", "Read the active first-party API capability document.")
    ];
}
