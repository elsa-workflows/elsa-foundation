using Elsa.Workflows.Design.Persistence.Core.Models;

namespace Elsa.Workflows.Design.Api.Models;

internal sealed record WorkflowLibraryPermissions(bool CanAssignTags, bool CanManageFolders, bool CanManageTags, bool CanShareViews);
internal sealed record WorkflowOrganizationView(string DefinitionId, string? FolderId,
    IReadOnlyList<WorkflowFolder> FolderBreadcrumb, IReadOnlyList<WorkflowTagAssignment> Tags, string Revision,
    WorkflowLibraryPermissions Permissions)
{
    public static WorkflowOrganizationView From(WorkflowOrganization organization, WorkflowLibraryPermissions permissions) =>
        new(organization.DefinitionId, organization.FolderId, organization.FolderBreadcrumb, organization.Tags, organization.Revision, permissions);
}
internal sealed record WorkflowLibraryPageView(IReadOnlyList<WorkflowDefinitionView> Items,
    string? NextContinuationToken, int TotalCount, WorkflowLibraryPermissions Permissions);
internal sealed record WorkflowTagPageView(IReadOnlyList<WorkflowTag> Items, string? NextContinuationToken,
    WorkflowLibraryPermissions Permissions);
internal sealed record WorkflowViewPermissions(bool CanShareViews);
internal sealed record WorkflowLibraryViewsView(IReadOnlyList<WorkflowLibraryViewView> Items, WorkflowViewPermissions Permissions);
internal sealed record WorkflowLibraryViewView(string Id, string Name, bool Shared, string OwnerId,
    WorkflowLibraryQuery Query, IReadOnlyList<string> Columns, string Revision, int SchemaVersion, bool CanEdit, bool CanDelete)
{
    public static WorkflowLibraryViewView From(WorkflowLibraryView view, string subjectId, bool canShare)
    {
        var allowed = view.Shared ? canShare : string.Equals(view.OwnerId, subjectId, StringComparison.Ordinal);
        return new(view.Id, view.Name, view.Shared, view.OwnerId, view.Query, view.Columns, view.Revision, view.SchemaVersion, allowed, allowed);
    }
}

/// <summary>The resource supplied to host permission handlers for a definition or folder operation.</summary>
public sealed record WorkflowLibraryResource(string? DefinitionId = null, string? FolderId = null);

internal sealed record ListWorkflowFolders(string? ParentId = null, int PageSize = 50, string? ContinuationToken = null);
internal sealed record GetWorkflowFolder(string FolderId);
internal sealed record CreateWorkflowFolder(string Name, string? ParentId = null);
internal sealed record RenameWorkflowFolder(string FolderId, string Name, string? Revision = null);
internal sealed record MoveWorkflowFolder(string FolderId, string? ParentId = null, string? Revision = null);
internal sealed record DeleteEmptyWorkflowFolder(string FolderId, string? Revision = null);
internal sealed record GetFolderDeletionPreview(string FolderId);
internal sealed record DeleteWorkflowFolder(string FolderId, string PreviewRevision, bool DeleteWorkflows, string OperationKey);
internal sealed record FolderDeletionView(WorkflowFolder Folder, WorkflowFolder? Parent, int WorkflowCount,
    int DeletedWorkflowCount, int ChildFolderCount, string Revision)
{
    public static FolderDeletionView From(FolderDeletionPreview preview) => new(preview.Folder, preview.Parent,
        preview.Workflows.Count(workflow => !workflow.Deleted), preview.Workflows.Count(workflow => workflow.Deleted),
        preview.Descendants.Count(folder => folder.ParentId == preview.Folder.Id), preview.Revision);
}
internal sealed record MoveWorkflowDefinitions(IReadOnlyList<string> DefinitionIds, string? FolderId = null, string? OperationKey = null);
internal sealed record ListWorkflowLibrary(string? SearchTerm = null, string State = "active", string? FolderId = null,
    bool Unfiled = false, bool IncludeDescendants = false, string? TagFilters = null, bool FavoritesOnly = false,
    string Sort = "name", int PageSize = 50, string? ContinuationToken = null, string? PublicationState = null);
internal sealed record GetWorkflowOrganization(string DefinitionId);
internal sealed record ReplaceWorkflowTags(string DefinitionId, IReadOnlyList<WorkflowTagAssignment> Tags,
    string Revision, string? OperationKey = null);
internal sealed record ListWorkflowTags(string? Search = null, int PageSize = 50, string? ContinuationToken = null);
internal sealed record GetWorkflowTag(string TagId);
internal sealed record SaveWorkflowTag(string TagId, string Name, string? Description = null, string Mode = "marker",
    string Cardinality = "single", bool Deprecated = false, IReadOnlyList<WorkflowTagValue>? Values = null,
    string? Revision = null)
{
    public WorkflowTagInput ToInput() => new(Name, Description, Mode, Cardinality, Deprecated, Values, Revision);
}
/// <summary>The tag create body: the tag input plus an optional client operation key (spec 1193 FR-021), additive to the former body.</summary>
/// <remarks>The same key with the same input returns the tag that key created; with different input it is a 409. A store
/// without key support answers a keyed create with 501.</remarks>
internal sealed record CreateWorkflowTag(string Name, string? Description = null, string Mode = "marker",
    string Cardinality = "single", bool Deprecated = false, IReadOnlyList<WorkflowTagValue>? Values = null,
    string? Revision = null, string? OperationKey = null)
{
    public WorkflowTagInput ToInput() => new(Name, Description, Mode, Cardinality, Deprecated, Values, Revision);
}
internal sealed record ListWorkflowViews;
/// <summary>The view create body: the view input plus an optional client operation key (spec 1193 FR-021), additive to the former body.</summary>
internal sealed record CreateWorkflowView(string Name, WorkflowLibraryQuery Query, bool Shared = false,
    IReadOnlyList<string>? Columns = null, string? Revision = null, string? OperationKey = null)
{
    public WorkflowLibraryViewInput ToInput() => new(Name, Query, Shared, Columns, Revision);
}
internal sealed record SaveWorkflowView(string ViewId, string Name, WorkflowLibraryQuery Query, bool Shared = false,
    IReadOnlyList<string>? Columns = null, string? Revision = null)
{
    public WorkflowLibraryViewInput ToInput() => new(Name, Query, Shared, Columns, Revision);
}
internal sealed record DeleteWorkflowView(string ViewId, string Revision);
internal sealed record SetWorkflowFavorite(string DefinitionId);
