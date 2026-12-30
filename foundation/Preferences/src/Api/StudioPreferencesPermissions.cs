using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Studio.Preferences.Core;

internal static class StudioPreferencesPermissions
{
    public const string OwnerId = "elsa.studio.preferences";

    public const string Read = "studio/preferences:read";
    public const string Write = "studio/preferences:write";
    public const string ManageDefaults = "studio/preferences/defaults:manage";
}

internal sealed class StudioPreferencesPermissionContributor : IPermissionContributor
{
    public string OwnerId => StudioPreferencesPermissions.OwnerId;

    public IEnumerable<Permission> Contribute() =>
    [
        new(StudioPreferencesPermissions.Read, "Read Studio preferences", "Studio", "Read personal Studio preference documents and the ones that apply to every user."),
        new(
            StudioPreferencesPermissions.Write,
            "Write Studio preferences",
            "Studio",
            "Create and update personal Studio preference documents."),
        new(
            StudioPreferencesPermissions.ManageDefaults,
            "Manage Studio preference defaults",
            "Studio",
            "Change the Studio preferences that apply to every user of a tenant and host, such as the default Home layout.")
    ];
}
