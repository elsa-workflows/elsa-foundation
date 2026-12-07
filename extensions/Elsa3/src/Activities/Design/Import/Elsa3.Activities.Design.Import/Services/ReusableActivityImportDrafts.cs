using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa3.Activities.Design.Import.Models;

namespace Elsa3.Activities.Design.Import.Services;

/// <summary>
/// The Design-owned draft an imported reusable version is published from (spec 246 R-4): the graph manifest as the
/// provider payload, the converted contract, and source-authored node positions at revision 1. Ids derive from the Elsa 3 source
/// version and the converter revision, so the commit and a resumed publish phase build the same draft, and a later
/// converter revision gets its own.
/// </summary>
public static class ReusableActivityImportDrafts
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    /// <summary>The graph activity provider's key; the import writes its schema-2 manifest.</summary>
    public const string GraphProviderKey = "elsa.activity-graph";

    public const string GraphProviderSchemaVersion = "2";

    /// <param name="headVersionId">The definition head the draft starts from, or null for its first version.</param>
    public static ActivityDefinitionDraft Draft(ImportedReusableActivityVersion version, string? headVersionId) => new()
    {
        Id = version.DraftId,
        TenantId = version.TenantId,
        DefinitionId = version.DefinitionId,
        Revision = 1,
        SourceVersionId = headVersionId,
        PresentationLabel = version.ConverterRevision == 0
            ? $"Elsa 3 v{version.Version.Split('.')[0]}"
            : $"Elsa 3 v{version.Version.Split('.')[0]} (converter revision {version.ConverterRevision})",
        Status = ActivityDefinitionDraftStatus.Active,
        State = new(
            version.Contract,
            new ActivityProviderManifest(GraphProviderKey, GraphProviderSchemaVersion, version.GraphManifest.Clone()),
            new Dictionary<string, string>()),
        CreatedAt = version.CreatedAt,
        LastModifiedAt = version.CreatedAt
    };

    /// <summary>Preserves the converted nodes' positions as graph-activity layout metadata.</summary>
    public static ActivityDefinitionDraftLayout Layout(ImportedReusableActivityVersion version) => new()
    {
        Id = ReusableActivityImportIdentity.ActivityDraftLayout(version.SourceVersionId, version.ConverterRevision),
        TenantId = version.TenantId,
        DraftId = version.DraftId,
        Revision = 1,
        Records = version.Layout
            .Select(position => new ActivityLayoutRecord(
                position.NodeId,
                JsonSerializer.SerializeToElement(new { position.X, position.Y }, Json)))
            .ToArray(),
        CreatedAt = version.CreatedAt,
        LastModifiedAt = version.CreatedAt
    };
}
