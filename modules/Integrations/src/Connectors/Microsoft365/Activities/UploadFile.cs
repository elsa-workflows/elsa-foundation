using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.UploadFile", Icon = "upload")]
[Version("1.0.1")]
[RefusesSecretBinding(nameof(Content), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class UploadFile(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ConnectorRetryPolicy? retryPolicy = null)
    : Microsoft365Activity<GraphDriveItem>(httpClientFactory, connectionApplicator, retryPolicy)
{
    [ActivityInput(Key = nameof(DriveId), DisplayName = "Drive id", Tier = InputTier.Optional, Description = "OneDrive or SharePoint drive id. Default the signed-in user's drive.")]
    public string? DriveId { get; set; }

    [ActivityInput(Key = nameof(ItemPath), DisplayName = "Item path", Tier = InputTier.Optional, Description = "Path under the drive root, for example /Reports/note.txt.")]
    public string? ItemPath { get; set; }

    [ActivityInput(Key = nameof(FileName), DisplayName = "File name", Tier = InputTier.Optional, Description = "Used as /{FileName} when Item path is empty.")]
    public string? FileName { get; set; }

    [ActivityInput(Key = nameof(Content), DisplayName = "Content", Tier = InputTier.Essential, Description = "File bytes. Uploads up to 4 MB with PUT /content; larger files use createUploadSession. Chunk PUTs do not send Authorization.")]
    public byte[]? Content { get; set; }

    [ActivityInput(Key = nameof(ConflictBehavior), DisplayName = "Conflict behavior", Tier = InputTier.Optional, Description = "rename, replace, or fail. Default rename. Sent on the simple PUT and on createUploadSession.")]
    public string? ConflictBehavior { get; set; }

    [ActivityInput(Key = nameof(UserId), DisplayName = "User id", Tier = InputTier.Optional, Description = "User id or UPN when Drive id is empty. Default /me/drive. Requires Files.ReadWrite (or Sites.ReadWrite.All for SharePoint drives).")]
    public string? UserId { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (Content is null)
        {
            return Fault(Microsoft365ErrorCodes.InvalidInput, "Upload File requires Content bytes.");
        }

        var path = ResolveItemPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return Fault(Microsoft365ErrorCodes.InvalidInput, "Upload File requires Item path or File name.");
        }

        try
        {
            var conflictBehavior = GraphPayloads.ConflictBehavior(ConflictBehavior);
            var itemPath = Microsoft365Paths.DriveItemByPath(DriveId, UserId, path);
            var root = await CreateClient()
                .UploadItemAsync(
                    itemPath,
                    Content,
                    conflictBehavior,
                    Connection,
                    context.CancellationToken,
                    string.IsNullOrWhiteSpace(DriveId) ? Microsoft365Scopes.FilesReadWrite : Microsoft365Scopes.SitesReadWriteAll)
                .ConfigureAwait(false);

            var item = GraphPayloads.ReadDriveItem(root);
            if (string.IsNullOrWhiteSpace(item.Name))
            {
                item = item with { Name = Microsoft365Paths.FileNameFromPath(path) };
            }

            return Complete(item);
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }

    private string? ResolveItemPath()
    {
        if (!string.IsNullOrWhiteSpace(ItemPath))
            return ItemPath.Trim();
        return string.IsNullOrWhiteSpace(FileName) ? null : FileName.Trim();
    }
}
