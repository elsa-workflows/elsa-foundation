using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Configuration;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Primitives.Entities;
using Microsoft.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore;

public abstract class WorkflowsDesignDbContext(DbContextOptions options) : DbContext(options), IEfSchemaVersionedContext
{
    public DbSet<WorkflowDefinition> Definitions => Set<WorkflowDefinition>();
    public DbSet<WorkflowDefinitionVersion> Versions => Set<WorkflowDefinitionVersion>();
    public DbSet<WorkflowDefinitionDraft> Drafts => Set<WorkflowDefinitionDraft>();
    public DbSet<WorkflowDefinitionDraftLayout> DraftLayouts => Set<WorkflowDefinitionDraftLayout>();
    public DbSet<WorkflowDefinitionVersionLayout> VersionLayouts => Set<WorkflowDefinitionVersionLayout>();
    internal DbSet<WorkflowTemplateEntity> Templates => Set<WorkflowTemplateEntity>();
    internal DbSet<WorkflowFolderEntity> Folders => Set<WorkflowFolderEntity>();
    internal DbSet<WorkflowOrganizationEntity> Organizations => Set<WorkflowOrganizationEntity>();
    internal DbSet<WorkflowTagEntity> Tags => Set<WorkflowTagEntity>();
    internal DbSet<WorkflowTagAssignmentEntity> TagAssignments => Set<WorkflowTagAssignmentEntity>();
    internal DbSet<WorkflowLibraryViewEntity> LibraryViews => Set<WorkflowLibraryViewEntity>();
    internal DbSet<WorkflowFavoriteEntity> Favorites => Set<WorkflowFavoriteEntity>();
    internal DbSet<WorkflowLibraryAuditEntity> LibraryAudit => Set<WorkflowLibraryAuditEntity>();
    internal DbSet<WorkflowLibraryFenceEntity> LibraryFences => Set<WorkflowLibraryFenceEntity>();
    public DbSet<DesignOperationEntity> Operations => Set<DesignOperationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The host's optional schema; nothing changes when none is configured.
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.AddSourceRevisions("elsa_workflow_sources", Database.ProviderName!);
        DesignEntityConfigurations.ConfigureDefinition(modelBuilder.Entity<WorkflowDefinition>());
        DesignEntityConfigurations.ConfigureVersion(modelBuilder.Entity<WorkflowDefinitionVersion>());
        DesignEntityConfigurations.ConfigureDraft(modelBuilder.Entity<WorkflowDefinitionDraft>());
        DesignEntityConfigurations.ConfigureDraftLayout(modelBuilder.Entity<WorkflowDefinitionDraftLayout>());
        DesignEntityConfigurations.ConfigureVersionLayout(modelBuilder.Entity<WorkflowDefinitionVersionLayout>());
        DesignEntityConfigurations.ConfigureOperation(modelBuilder.Entity<DesignOperationEntity>());
        DesignEntityConfigurations.ConfigureTemplate(modelBuilder.Entity<WorkflowTemplateEntity>());
        WorkflowLibraryEntityConfigurations.Configure(modelBuilder);
        modelBuilder.MapSchemaFinalization(WorkflowsDesignEfModule.HistoryModuleName);
        ConfigureProvider(modelBuilder);
        // Installed unconditionally, so this context reads a frame whatever wrote it. Nothing here enables an
        // encoder: with no codec configured these columns are written exactly as they were before.
        modelBuilder.UseElsaPayloadColumns(
            this,
            "Content",
            "ContentJson",
            "StateSource",
            "RecordsJson",
            "ActivityPresentationJson",
            "ResultJson", "ValuesJson", "BeforeJson", "AfterJson");
        modelBuilder.IndexSchemaVersionStamps();
    }

    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);

    EfSchemaChain IEfSchemaVersionedContext.SchemaChain => WorkflowsDesignEfModule.Chain;

    /// <summary>Every instance checks its rows' stamps, however its options were built.</summary>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        EfSchemaVersionMaterializationInterceptor.EnsureAdded(optionsBuilder);
        EfMigrationsHistory.EnsureAdded(optionsBuilder);
    }

    /// <summary>
    /// The string columns this module compares or orders in SQL beyond the ones a key or an index already
    /// covers: lookup hashes, the identity columns beside them, the ordinal-normalized search projections
    /// the definition list filters with <c>Contains</c>, and the sort keys. The serialized columns
    /// (<c>StateSource</c>, <c>RecordsJson</c>, <c>ActivityPresentationJson</c>, <c>ResultJson</c>,
    /// <c>DeletedReason</c>) are absent because no filter or sort uses them. The one query that compares a
    /// version's content with its draft's names the collation itself.
    /// </summary>
    private static readonly string[] OrdinallyComparedColumns =
    [
        "Id", "IdLookupHash", "TenantId", "ScopeKey",
        "IdSearchKey", "NameSearchKey", "DescriptionSearchKey",
        // Name and Description are filtered with ==; substring search goes through the search keys above.
        "Name", "Description",
        "DefinitionId", "DefinitionIdLookupHash",
        "WorkflowDefinitionId", "WorkflowDefinitionIdLookupHash",
        "WorkflowDefinitionDraftId", "WorkflowDefinitionDraftIdLookupHash",
        "WorkflowDefinitionVersionId", "WorkflowDefinitionVersionIdLookupHash",
        "SourceVersionId", "Version", "SemVerSortKey",
        "OperationKind", "OperationKey", "OperationKindLookupHash", "OperationKeyLookupHash",
        "RequestFingerprint", "ResultFingerprint", "ParentId", "ParentKey", "NormalizedName", "NameHash", "Path",
        "FolderId", "DefinitionHash", "TagId", "ValueKey", "OwnerId", "OwnerHash", "SubjectId", "SubjectHash", "Revision", "LibraryIdentitySortKey"
    ];

    /// <summary>Binds this module's ordinal columns to <paramref name="providerName"/>'s binary collation, per column.</summary>
    protected static void ApplyOrdinalCollation(ModelBuilder modelBuilder, string providerName) =>
        EfOrdinalCollation.Apply(modelBuilder, providerName, OrdinallyComparedColumns);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        PrepareDefinitionKeys();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        PrepareDefinitionKeys();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void PrepareDefinitionKeys()
    {
        // Existing domain commands/layouts remain atomic, but source content is stored once by the shared model.
        foreach (var entry in ChangeTracker.Entries<WorkflowDefinitionDraft>().Where(x => x.State == EntityState.Added).ToArray())
        {
            var draft = entry.Entity;
            if (draft.Source is null)
            {
                draft.Source = EfSourceRevisions.NewCopy(WorkflowSourceRevisions.Scope(draft.TenantId), draft.WorkflowDefinitionId,
                    draft.Id, draft.Id, WorkflowSourceRevisions.Profile, draft.StateSource ?? "");
                draft.SourceKey = draft.Source.Key;
                Add(draft.Source);
            }
            EfSourceRevisions.ValidateCopy(draft.Source, WorkflowSourceRevisions.Scope(draft.TenantId), draft.WorkflowDefinitionId, draft.Id);
        }

        foreach (var entry in ChangeTracker.Entries<WorkflowDefinitionDraft>().Where(x => x.State == EntityState.Deleted).ToArray())
        {
            var draft = entry.Entity;
            var source = draft.Source ?? throw new InvalidOperationException("Workflow draft source is unavailable.");
            if (!source.Discarded) EfSourceRevisions.StageDiscard(this, source, WorkflowSourceRevisions.Scope(draft.TenantId), draft.WorkflowDefinitionId, draft.Id, source.Revision);
        }
        EfSchemaVersionMaterializationInterceptor.StampWrites(this);
        foreach (var entry in ChangeTracker.Entries()
                     .Where(entry => entry.Entity is TenantEntity or DesignOperationEntity)
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            var tenantId = entry.Entity switch
            {
                TenantEntity tenant => tenant.TenantId,
                DesignOperationEntity operation => operation.TenantId,
                _ => throw new InvalidOperationException("Unsupported workflow-design tenant entity.")
            };
            entry.Property(Stores.EfDesignSupport.ScopeKeyProperty).CurrentValue = Stores.EfDesignSupport.ScopeKey(tenantId);
        }
        foreach (var entry in ChangeTracker.Entries<WorkflowDefinition>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            Stores.EfDesignSupport.SetDefinitionSearchKeys(this, entry.Entity);
            entry.Property("LibraryModifiedTicks").CurrentValue = entry.Entity.LastModifiedAt.UtcTicks;
        }
        foreach (var entry in ChangeTracker.Entries<WorkflowDefinitionVersion>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            ValidateIdentity(entry.Entity.Id, nameof(WorkflowDefinitionVersion.Id));
            ValidateOptionalIdentity(entry.Entity.TenantId, nameof(WorkflowDefinitionVersion.TenantId));
            ValidateIdentity(entry.Entity.DefinitionId, nameof(WorkflowDefinitionVersion.DefinitionId));
            ValidateIdentity(entry.Entity.Version, nameof(WorkflowDefinitionVersion.Version));
            ValidateIdentity(entry.Entity.SemVerSortKey, nameof(WorkflowDefinitionVersion.SemVerSortKey));
            ValidateOptionalIdentity(entry.Entity.SourceDraftId, nameof(WorkflowDefinitionVersion.SourceDraftId));
            entry.Entity.IdLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.Id);
            entry.Entity.DefinitionIdLookupHash = Stores.EfDesignSupport.LookupHash(Stores.EfDesignSupport.SearchKey(entry.Entity.DefinitionId));
        }
        foreach (var entry in ChangeTracker.Entries<WorkflowDefinitionDraft>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            ValidateIdentity(entry.Entity.Id, nameof(WorkflowDefinitionDraft.Id));
            ValidateOptionalIdentity(entry.Entity.TenantId, nameof(WorkflowDefinitionDraft.TenantId));
            ValidateIdentity(entry.Entity.WorkflowDefinitionId, nameof(WorkflowDefinitionDraft.WorkflowDefinitionId));
            ValidateOptionalIdentity(entry.Entity.SourceVersionId, nameof(WorkflowDefinitionDraft.SourceVersionId));
            entry.Entity.IdLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.Id);
            entry.Entity.WorkflowDefinitionIdLookupHash = Stores.EfDesignSupport.LookupHash(Stores.EfDesignSupport.SearchKey(entry.Entity.WorkflowDefinitionId));
            entry.Property("LibraryModifiedTicks").CurrentValue = entry.Entity.LastModifiedAt.UtcTicks;
            entry.Property("LibraryCreatedTicks").CurrentValue = entry.Entity.CreatedAt.UtcTicks;
            entry.Property("LibraryIdentitySortKey").CurrentValue = string.Concat(entry.Entity.Id.Select(character => ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
        }
        foreach (var entry in ChangeTracker.Entries<WorkflowDefinitionDraftLayout>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            ValidateIdentity(entry.Entity.Id, nameof(WorkflowDefinitionDraftLayout.Id));
            ValidateOptionalIdentity(entry.Entity.TenantId, nameof(WorkflowDefinitionDraftLayout.TenantId));
            ValidateIdentity(entry.Entity.WorkflowDefinitionDraftId, nameof(WorkflowDefinitionDraftLayout.WorkflowDefinitionDraftId));
            entry.Entity.IdLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.Id);
            entry.Entity.WorkflowDefinitionDraftIdLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.WorkflowDefinitionDraftId);
        }
        foreach (var entry in ChangeTracker.Entries<WorkflowDefinitionVersionLayout>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            ValidateIdentity(entry.Entity.Id, nameof(WorkflowDefinitionVersionLayout.Id));
            ValidateOptionalIdentity(entry.Entity.TenantId, nameof(WorkflowDefinitionVersionLayout.TenantId));
            ValidateIdentity(entry.Entity.WorkflowDefinitionVersionId, nameof(WorkflowDefinitionVersionLayout.WorkflowDefinitionVersionId));
            entry.Entity.IdLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.Id);
            entry.Entity.WorkflowDefinitionVersionIdLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.WorkflowDefinitionVersionId);
        }
        foreach (var entry in ChangeTracker.Entries<DesignOperationEntity>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            ValidateOptionalIdentity(entry.Entity.TenantId, nameof(DesignOperationEntity.TenantId));
            ValidateBounded(entry.Entity.OperationKind, DesignOperationKey.MaximumLength, nameof(DesignOperationEntity.OperationKind));
            ValidateBounded(entry.Entity.OperationKey, DesignOperationKey.MaximumLength, nameof(DesignOperationEntity.OperationKey));
            DesignOperationKey.Validate(new DesignOperationKey(entry.Entity.OperationKey), entry.Entity.OperationKind);
            entry.Entity.OperationKindLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.OperationKind);
            entry.Entity.OperationKeyLookupHash = Stores.EfDesignSupport.LookupHash(entry.Entity.OperationKey);
            ValidateBounded(entry.Entity.RequestFingerprint, 128, nameof(DesignOperationEntity.RequestFingerprint));
            ValidateBounded(entry.Entity.ResultFingerprint, 128, nameof(DesignOperationEntity.ResultFingerprint));
        }
    }

    private static void ValidateIdentity(string value, string parameterName) => WorkflowDefinitionLimits.ValidateIdentity(value, parameterName);

    private static void ValidateOptionalIdentity(string? value, string parameterName)
    {
        if (value is not null)
            ValidateIdentity(value, parameterName);
    }

    private static void ValidateBounded(string value, int maximumLength, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (value.Length > maximumLength)
            throw new ArgumentException($"Workflow-design values cannot exceed {maximumLength} UTF-16 code units.", parameterName);
    }

    protected static void ConfigureDateTime(ModelBuilder modelBuilder, string columnType)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        foreach (var property in entityType.GetProperties().Where(x => x.ClrType == typeof(DateTimeOffset) || x.ClrType == typeof(DateTimeOffset?)))
            property.SetColumnType(columnType);
    }

    protected static void ConfigureLongText(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        foreach (var property in entityType.GetProperties().Where(x => x.Name is "Content" or "StateSource" or "RecordsJson" or "ActivityPresentationJson" or "ResultJson"))
            property.SetColumnType("longtext");
    }

    protected static void ConfigureText(ModelBuilder modelBuilder, string columnType)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        foreach (var property in entityType.GetProperties().Where(x => x.Name is "Content" or "StateSource" or "RecordsJson" or "ActivityPresentationJson" or "ResultJson"))
            property.SetColumnType(columnType);
    }
}
