using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;

[EfSchemaContentAddressed("Keyed by scope and artifact id, and the artifact id is the hash of the executable's content.")]
internal sealed class WorkflowExecutableEntity
{
    public bool IsModelMaterial { get; set; }
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string ArtifactId { get; set; } = null!;
    public string ArtifactIdHash { get; set; } = null!;
    public string ArtifactHash { get; set; } = null!;
    public string ArtifactIdOrderKey { get; set; } = null!;
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
    public string IncarnationId { get; set; } = null!;
}

internal sealed class WorkflowExecutableCoordinationEntity
{
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string ArtifactId { get; set; } = null!;
    public string ArtifactIdHash { get; set; } = null!;
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
    /// <summary>When the executable was last saved, as itself or as the child of a saved one. A publish follows its save.</summary>
    public long SavedAtUtcTicks { get; set; }
    public long Revision { get; set; }
    public string IncarnationId { get; set; } = null!;
}

/// <summary>
/// One root-write lease on one workflow executable. Each holder writes only its own row, so concurrent
/// executions of one artifact never contend on a shared record; the coordination row keeps only the deletion guard.
/// </summary>
/// <summary>One executable that another one runs as a child. It is written and deleted with the parent.</summary>
internal sealed class WorkflowExecutableDependencyEntity
{
    public string ScopeKeyHash { get; set; } = null!;
    public string ParentArtifactIdHash { get; set; } = null!;
    public string ChildArtifactIdHash { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
}

internal sealed class WorkflowExecutableRootWriteLeaseEntity
{
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string ArtifactId { get; set; } = null!;
    public string ArtifactIdHash { get; set; } = null!;
    public string LeaseId { get; set; } = null!;
    public string Token { get; set; } = null!;
    public long ExpiresAtUtcTicks { get; set; }
    public string IncarnationId { get; set; } = null!;
    public long Revision { get; set; }
    public string SchemaVersion { get; set; } = null!;
}

[EfSchemaContentAddressed("An executable activity template is identified by the hash of its content, which its row projects as TemplateHash.")]
internal sealed class ExecutableActivityTemplateEntity
{
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string TemplateId { get; set; } = null!;
    public string TemplateIdHash { get; set; } = null!;
    public string TemplateHash { get; set; } = null!;
    public string TemplateHashHash { get; set; } = null!;
    public string TemplateIdOrderKey { get; set; } = null!;
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
    public long Revision { get; set; }
    public string IncarnationId { get; set; } = null!;
}

[EfSchemaContentAddressed("Keyed by scope and a template's content hash, which its content restates: it is the claim that makes that hash name one template, so a rewrite could forge the claim.")]
internal sealed class ExecutableActivityTemplateHashClaimEntity
{
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string TemplateHash { get; set; } = null!;
    public string TemplateHashHash { get; set; } = null!;
    public string TemplateId { get; set; } = null!;
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
    public long Revision { get; set; }
    public string IncarnationId { get; set; } = null!;
}

public sealed class WorkflowExecutableSourceReferenceEntity
{
    public string Id { get; set; } = null!;
    public string SourceReferenceId { get; set; } = null!;
    public string SourceReferenceIdHash { get; set; } = null!;
    public string SourceReferenceIdOrderKey { get; set; } = null!;
    public string ArtifactId { get; set; } = null!;
    public string ArtifactIdHash { get; set; } = null!;
    public string DefinitionVersionId { get; set; } = null!;
    public string DefinitionVersionIdHash { get; set; } = null!;
    public string DefinitionId { get; set; } = null!;
    public string DefinitionIdHash { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string ScopeKeyOrderKey { get; set; } = null!;
    public string Scope { get; set; } = null!;
    public bool IsRetired { get; set; }
    public long? ExpiresAtUtcTicks { get; set; }
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
    public long Revision { get; set; }
    public string IncarnationId { get; set; } = null!;
}
