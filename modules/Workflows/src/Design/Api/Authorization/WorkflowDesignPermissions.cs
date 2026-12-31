using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Workflows.Design.Api.Authorization;

/// <summary>Workflow Design permissions and the visibility check for reading definitions.</summary>
internal static class WorkflowDesignPermissions
{
    public const string Read = "workflows/design:read";
    public const string Manage = "workflows/design:manage";

    public const string AssignTags = "workflows/design/tag-assignments:manage";

    public const string ManageTags = "workflows/design/tags:manage";

    public const string ShareViews = "workflows/design/views:share";

    /// <summary>Owned by the Publishing API. Deleting a published workflow also unpublishes it.</summary>
    public const string ManagePublishing = "workflows/publishing:manage";

    public static bool MayRestrictDefinitions(IPermissionResourceHandler handler) =>
        handler.MayRestrictIndividualResources(Read);
}
