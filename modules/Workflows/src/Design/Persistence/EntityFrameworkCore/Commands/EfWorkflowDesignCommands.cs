using System.Text.Json;
using Elsa.Primitives.Contracts;
using Elsa.Primitives.Exceptions;
using Elsa.Primitives.Versioning;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Services;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Persistence.Core.Contracts;
using Elsa.Locking.Core;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Design.Core.Events;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Events;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Commands;

public abstract class EfDesignCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic)
{
    protected WorkflowsDesignDbContext Db => db;
    protected IPersistenceAccessContextAccessor Access => access;
    protected IDesignAtomicWriter Atomic => atomic;
    protected void Tenant(string? id) => EfDesignSupport.EnsureTenant(access, id);
    protected string? WriteTenant(string? id)
    {
        var effective = id ?? Access.Current.Scope?.Value;
        Tenant(effective);
        return effective;
    }
    protected IQueryable<T> Scoped<T>(IQueryable<T> query, Func<T, string?> tenant) where T : class => EfDesignSupport.InScope(query, access, tenant);
    protected static DateTimeOffset Now => DateTimeOffset.UtcNow;
    protected static WorkflowDefinitionState EmptyState() => new([], null, [], [], null);
    protected static WorkflowDefinitionDraft Draft(string id, string definitionId, string? tenant, WorkflowDefinitionState state, string? sourceVersionId = null) => new() { Id = id, WorkflowDefinitionId = definitionId, TenantId = tenant, StateSource = null, State = state, SourceVersionId = sourceVersionId, CreatedAt = Now, LastModifiedAt = Now };
    protected void SaveDraftState(WorkflowDefinitionDraft row, WorkflowDefinitionState state, string operation) { row.State = state; row.StateSource = EfDesignSupport.WriteState(Serializer, state, operation); }
    protected IPayloadSerializer Serializer = null!;
    protected static void SaveLayout(WorkflowsDesignDbContext db, WorkflowDefinitionDraftLayout row, IReadOnlyCollection<DesignMetadataRecord> records, IReadOnlyCollection<ActivityPresentationRecord>? presentation = null) { EfDesignSupport.SetLayout(db, row, records, presentation); }
    protected static void SaveVersionLayout(WorkflowsDesignDbContext db, WorkflowDefinitionVersionLayout row, IReadOnlyCollection<DesignMetadataRecord> records, IReadOnlyCollection<ActivityPresentationRecord>? presentation = null) { EfDesignSupport.SetLayout(db, row, records, presentation); }
    protected static T RequireOutcome<T>(DesignAtomicWriteResult<T> outcome, string operationKind, DesignOperationKey key) => outcome.Status switch
    {
        DesignAtomicWriteStatus.Committed or DesignAtomicWriteStatus.Reconciled or DesignAtomicWriteStatus.Replayed => outcome.Value!,
        DesignAtomicWriteStatus.Conflict => throw new InvalidOperationException($"Design operation '{operationKind}/{key.Value}' conflicts with an earlier request."),
        DesignAtomicWriteStatus.Rejected => throw new InvalidOperationException($"Design operation '{operationKind}/{key.Value}' was rejected."),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome.Status))
    };

    protected static bool IsSemanticVersionIdentityViolation(Exception exception)
    {
        if (!EfRelationalExceptionClassifier.IsUniqueConstraintViolation(exception))
            return false;

        for (var current = (Exception?)exception; current is not null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains(WorkflowsDesignEfModule.VersionIdentityIndex, StringComparison.OrdinalIgnoreCase) ||
                message.Contains("DefinitionIdLookupHash", StringComparison.Ordinal) &&
                message.Contains("SemVerSortKey", StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}

public sealed class EfAddWorkflowDefinitionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IPayloadSerializer serializer, IIdentityGenerator identities, IDistributedLockProvider? lockProvider = null) : EfDesignCommand(db, access, atomic), IAddWorkflowDefinitionCommand
{
    /// <summary>Preserves the published constructor for callers that do not use workflow folders.</summary>
    public EfAddWorkflowDefinitionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access,
        IDesignAtomicWriter atomic, IPayloadSerializer serializer, IIdentityGenerator identities)
        : this(db, access, atomic, serializer, identities, null) { }

    public Task<WorkflowDefinitionCreated> Execute(DesignOperationKey key, WorkflowDefinition definition, WorkflowDefinitionDraft draft, CancellationToken ct = default) => Execute(key, definition, draft, [], [], ct);
    public Task<WorkflowDefinitionCreated> Execute(DesignOperationKey key, WorkflowDefinition definition, WorkflowDefinitionDraft draft, IReadOnlyCollection<DesignMetadataRecord> layout, CancellationToken ct = default) => Execute(key, definition, draft, layout, [], ct);
    public Task<WorkflowDefinitionCreated> Execute(DesignOperationKey key, WorkflowDefinition definition, WorkflowDefinitionDraft draft, IReadOnlyCollection<DesignMetadataRecord> layout, IReadOnlyCollection<ActivityPresentationRecord> presentation, CancellationToken ct = default) =>
        ExecuteCore(key, definition, draft, layout, presentation, null, null, ct);

    public Task<WorkflowDefinitionCreated> Execute(DesignOperationKey key, WorkflowDefinition definition, WorkflowDefinitionDraft draft,
        IReadOnlyCollection<DesignMetadataRecord> layout, IReadOnlyCollection<ActivityPresentationRecord> presentation,
        string? folderId, string actorId, CancellationToken ct = default) =>
        ExecuteCore(key, definition, draft, layout, presentation, folderId, actorId, ct);

    private async Task<WorkflowDefinitionCreated> ExecuteCore(DesignOperationKey key, WorkflowDefinition definition, WorkflowDefinitionDraft draft,
        IReadOnlyCollection<DesignMetadataRecord> layout, IReadOnlyCollection<ActivityPresentationRecord> presentation,
        string? folderId, string? actorId, CancellationToken ct)
    {
        if (folderId is not null)
        {
            if (!folderId.StartsWith("folder-", StringComparison.Ordinal) || !Guid.TryParseExact(folderId[7..], "N", out _))
                throw new ArgumentException("The destination folder identity is invalid.");
            ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
            if (actorId.Length > 256) throw new ArgumentException("Actor identifiers cannot exceed 256 characters.");
        }
        await using var hierarchy = folderId is null ? null : await EfWorkflowLibraryStore.AcquireHierarchyAsync(Access, lockProvider, ct);
        using var lease = hierarchy is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct, hierarchy.HandleLostToken);
        var writeToken = lease?.Token ?? ct;
        ArgumentNullException.ThrowIfNull(definition); ArgumentNullException.ThrowIfNull(draft); definition.TenantId = WriteTenant(definition.TenantId); draft.TenantId = WriteTenant(draft.TenantId);
        if (!WorkflowDefinitionIdentity.Equals(definition.Id, draft.WorkflowDefinitionId)) throw new ArgumentException("The first draft must belong to the definition.", nameof(draft));
        draft.WorkflowDefinitionId = definition.Id;
        var operation = folderId is null ? "workflow.definition.create.v1" : "workflow.definition.create-in-folder.v1";
        Serializer = serializer; SaveDraftState(draft, draft.State, operation); var normalizedPresentation = ActivityPresentationRecord.NormalizeCollection(presentation);
        // All supported stores preserve microseconds. Stamp the row and its durable receipt at that
        // precision so the response agrees with a later read, even on providers with no sub-microsecond precision.
        EfDesignSupport.Stamp(definition, ToMicroseconds(Now));
        definition.CreatedAt = ToMicroseconds(definition.CreatedAt);
        EfDesignSupport.Stamp(draft, Now);
        var requestMaterial = new CreateWorkflowDefinitionRequestMaterial(
            definition.Name,
            definition.Description,
            definition.DeletedAt,
            definition.DeletedReason,
            definition.IsSourceOwned,
            draft.SourceVersionId,
            EfDesignSupport.StateHashValue(draft.StateSource!, operation),
            EfDesignSupport.LayoutMaterial(layout),
            EfDesignSupport.PresentationMaterial(normalizedPresentation));
        object material = folderId is null ? requestMaterial : new { requestMaterial, folderId, actorId };
        var result = await Atomic.ExecuteAsync(key, operation, material, [DesignPersistenceUnitNames.Definitions, DesignPersistenceUnitNames.Drafts, DesignPersistenceUnitNames.DraftLayouts], async token =>
        {
            if (folderId is not null)
            {
                await EfWorkflowLibraryStore.TouchFenceAsync(Db, Access, token);
                if (!await Scoped(Db.Folders, row => row.TenantId).AnyAsync(row => row.Id == folderId, token))
                    throw EntityNotFoundException.ForEntity(typeof(WorkflowFolder), folderId);
                var hash = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(definition.Id));
                Db.Organizations.Add(new WorkflowOrganizationEntity { Id = hash, TenantId = definition.TenantId,
                    DefinitionId = definition.Id, DefinitionHash = hash, FolderId = folderId,
                    Revision = Guid.NewGuid().ToString("N"), CreatedAt = Now, LastModifiedAt = Now });
                Db.LibraryAudit.Add(new WorkflowLibraryAuditEntity { Id = "audit-" + Guid.NewGuid().ToString("N"),
                    TenantId = definition.TenantId, TargetId = definition.Id, ActorId = actorId!, Operation = "workflow.create-in-folder",
                    OperationKey = key.Value, BeforeJson = "null", AfterJson = System.Text.Json.JsonSerializer.Serialize(new { folderId }), CreatedAt = Now, LastModifiedAt = Now });
            }
            EfDesignSupport.SetDefinitionSearchKeys(Db, definition); Db.Definitions.Add(definition); Db.Drafts.Add(draft);
            var sibling = WorkflowDefinitionDraftLayout.CreateFor(identities, draft.Id, layout, normalizedPresentation);
            sibling.TenantId = draft.TenantId; EfDesignSupport.Stamp(sibling, Now); EfDesignSupport.SetLayout(Db, sibling, layout, normalizedPresentation);
            Db.DraftLayouts.Add(sibling);
            return new WorkflowDefinitionCreated(definition.Id, draft.Id)
            {
                CreatedAt = definition.CreatedAt,
                LastModifiedAt = definition.LastModifiedAt
            };
        }, writeToken);

        if (result.CreatedAt != default)
            return result;

        // Older create receipts carry only IDs. The initial LastModifiedAt of an API-created
        // definition was its CreatedAt; a newer modification must not change the replayed create response.
        var persisted = await new EfWorkflowDefinitionStore(Db, Access).FindByIdAsync(result.DefinitionId, writeToken);
        return persisted is null
            ? result
            : result with { CreatedAt = persisted.CreatedAt, LastModifiedAt = persisted.CreatedAt };
    }

    private static DateTimeOffset ToMicroseconds(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));
}

public sealed class EfMaterializeWorkflowDefinitionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic) : EfDesignCommand(db, access, atomic), IMaterializeWorkflowDefinitionCommand
{
    public const string OperationKind = "workflow.definition.materialize.v1";

    public async Task<string> Execute(DesignOperationKey key, WorkflowDefinition definition, CancellationToken ct = default) { ArgumentNullException.ThrowIfNull(definition); definition.TenantId = WriteTenant(definition.TenantId); EfDesignSupport.Stamp(definition, Now); return await Atomic.ExecuteAsync(key, OperationKind, new MaterializeWorkflowDefinitionRequestMaterial(definition.Id, definition.Name, definition.Description, definition.DeletedAt is not null, definition.DeletedReason, definition.IsSourceOwned), [DesignPersistenceUnitNames.Definitions], async token => { EfDesignSupport.SetDefinitionSearchKeys(Db, definition); Db.Definitions.Add(definition); await Task.CompletedTask; return definition.Id; }, ct); }
}

public sealed class EfSaveWorkflowDefinitionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic) : EfDesignCommand(db, access, atomic), ISaveWorkflowDefinitionCommand
{
    public const string OperationKind = "workflow.definition.save.v1";

    public async Task Execute(DesignOperationKey key, WorkflowDefinition definition, CancellationToken ct = default) { ArgumentNullException.ThrowIfNull(definition); WorkflowDefinitionLimits.Validate(definition); Tenant(definition.TenantId); await Atomic.ExecuteAsync(key, OperationKind, new SaveWorkflowDefinitionRequestMaterial(definition.Id, definition.Name, definition.Description, definition.DeletedAt, definition.DeletedReason, definition.IsSourceOwned), [DesignPersistenceUnitNames.Definitions], async token => { var lookupHash = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(definition.Id)); var row = await Scoped(Db.Definitions, x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == lookupHash, token) ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinition), definition.Id); EfDesignSupport.EnsureDefinitionIdentity(definition.Id, row.Id, "workflow definition save lookup"); row.Name = definition.Name; row.Description = definition.Description; row.DeletedAt = definition.DeletedAt; row.DeletedReason = definition.DeletedReason; row.IsSourceOwned = definition.IsSourceOwned; row.LastModifiedAt = Now; EfDesignSupport.SetDefinitionSearchKeys(Db, row); return definition.Id; }, ct); }
}

public sealed class EfCreateDraftCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IIdentityGenerator identities, IPayloadSerializer serializer, IDistributedLockProvider? lockProvider = null, IInlineEventPublisher? inlineEvents = null, IDeferredEventPublisher? deferredEvents = null) : EfDesignCommand(db, access, atomic), ICreateDraftCommand
{
    public async Task<string> Execute(DesignOperationKey key, string workflowDefinitionId, WorkflowDefinitionState? initialState = null, IReadOnlyCollection<DesignMetadataRecord>? initialLayout = null, string? sourceVersionId = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowDefinitionId); Serializer = serializer; var state = initialState ?? EmptyState(); var id = identities.Generate(); var tenant = Access.Current.Scope?.Value; var draft = Draft(id, workflowDefinitionId, tenant, state, sourceVersionId); SaveDraftState(draft, state, "workflow.draft.create.v1"); var layout = initialLayout ?? []; return await ExecuteLocked(key, workflowDefinitionId, sourceVersionId, draft, layout, ct);
    }
    private async Task<string> ExecuteLocked(DesignOperationKey key, string definitionId, string? sourceVersionId, WorkflowDefinitionDraft draft, IReadOnlyCollection<DesignMetadataRecord> layout, CancellationToken ct)
    {
        if (lockProvider is null) throw new InvalidOperationException("Workflow design draft creation requires a distributed lock provider.");
        await using var handle = await lockProvider.AcquireLockAsync(WorkflowDesignPersistenceLockKeys.DraftKey(draft.Id), null, ct); return await ExecuteCore(key, definitionId, sourceVersionId, draft, layout, ct);
    }
    private async Task<string> ExecuteCore(DesignOperationKey key, string definitionId, string? sourceVersionId, WorkflowDefinitionDraft draft, IReadOnlyCollection<DesignMetadataRecord> layout, CancellationToken ct)
    {
        IReadOnlyList<ValidationError> errors = [];
        var outcome = await Atomic.ExecuteAsync(key, "workflow.draft.create.v1", new CreateDraftRequestMaterial(definitionId, EfDesignSupport.StateHashValue(draft.StateSource!, "workflow.draft.create.v1"), EfDesignSupport.LayoutMaterial(layout), sourceVersionId), [DesignPersistenceUnitNames.Drafts, DesignPersistenceUnitNames.DraftLayouts], async (_, token) =>
        {
            var definitionKey = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(definitionId));
            var definition = await Scoped(Db.Definitions.AsNoTracking(), x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == definitionKey, token) ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinition), definitionId);
            EfDesignSupport.EnsureDefinitionIdentity(definitionId, definition.Id, "workflow definition draft creation lookup");
            draft.WorkflowDefinitionId = definition.Id;
            draft.TenantId = WriteTenant(definition.TenantId);
            if (inlineEvents is not null)
                errors = (await inlineEvents.DeriveValidationErrorsAsync(draft, token)).ToArray();
            Db.Drafts.Add(draft);
            var sibling = WorkflowDefinitionDraftLayout.CreateFor(identities, draft.Id, layout);
            sibling.TenantId = draft.TenantId;
            EfDesignSupport.Stamp(sibling, Now);
            EfDesignSupport.SetLayout(Db, sibling, layout);
            Db.DraftLayouts.Add(sibling);
            return DesignAtomicWriteStage<string>.Accepted(draft.Id);
        }, cancellationToken: ct);
        var result = RequireOutcome(outcome, "workflow.draft.create.v1", key);
        if (outcome.ShouldPublishPostCommitOutcome && deferredEvents is not null)
        {
            var persistedEntity = await Scoped(Db.Drafts.AsNoTracking(), x => x.TenantId).SingleAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(result), CancellationToken.None);
            EfDesignSupport.EnsureExactIdentity(result, persistedEntity.Id, "workflow draft creation publication lookup");
            var persisted = EfDesignSupport.MapDraft(serializer, persistedEntity);
            await deferredEvents.Publish(new DraftCreated(persisted.Id, persisted.WorkflowDefinitionId, persisted.SourceVersionId), CancellationToken.None);
            await deferredEvents.Publish(new DraftValidated(persisted, errors), CancellationToken.None);
        }
        return result;
    }
}

public sealed class EfCloneDraftFromVersionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IIdentityGenerator identities, IPayloadSerializer serializer, IDistributedLockProvider? lockProvider = null, IInlineEventPublisher? inlineEvents = null, IDeferredEventPublisher? deferredEvents = null) : EfDesignCommand(db, access, atomic), ICloneDraftFromVersionCommand
{
    public const string OperationKind = "workflow.draft.clone-from-version.v1";

    public async Task<string> Execute(DesignOperationKey key, string sourceVersionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceVersionId); Serializer = serializer;
        if (lockProvider is null) throw new InvalidOperationException("Workflow draft cloning requires a distributed lock provider.");
        IReadOnlyList<ValidationError> errors = [];
        IDistributedSynchronizationHandle? draftLock = null;
        string result;
        try
        {
            var outcome = await Atomic.ExecuteAsync(key, OperationKind, new CloneDraftRequestMaterial(sourceVersionId), [DesignPersistenceUnitNames.Drafts, DesignPersistenceUnitNames.DraftLayouts], async (_, token) =>
            {
                // A transient atomic retry reruns the stage and allocates a fresh draft id.
                // Dispose the previous attempt's handle before acquiring the next one.
                if (draftLock is not null)
                {
                    await draftLock.DisposeAsync();
                    draftLock = null;
                }
                var source = await Scoped(Db.Versions.AsNoTracking(), x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(sourceVersionId), token) ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinitionVersion), sourceVersionId);
                EfDesignSupport.EnsureExactIdentity(sourceVersionId, source.Id, "workflow definition version clone lookup");
                Tenant(source.TenantId); var state = EfDesignSupport.ReadState(serializer, source.StateSource, OperationKind);
                var layout = await Scoped(Db.VersionLayouts.AsNoTracking(), x => x.TenantId).SingleOrDefaultAsync(x => x.WorkflowDefinitionVersionIdLookupHash == EfDesignSupport.LookupHash(sourceVersionId), token);
                if (layout is not null)
                    EfDesignSupport.EnsureExactIdentity(sourceVersionId, layout.WorkflowDefinitionVersionId, "workflow version layout clone lookup");
                var records = layout is null ? [] : EfDesignSupport.ReadLayout(layout.RecordsJson);
                var presentation = layout is null ? [] : EfDesignSupport.ReadPresentation(layout.ActivityPresentationJson);
                var id = identities.Generate(); var draft = Draft(id, source.DefinitionId, source.TenantId, state, sourceVersionId); SaveDraftState(draft, state, OperationKind);
                if (lockProvider is not null) draftLock = await lockProvider.AcquireLockAsync(WorkflowDesignPersistenceLockKeys.DraftKey(id), null, token);
                if (inlineEvents is not null) errors = (await inlineEvents.DeriveValidationErrorsAsync(draft, token)).ToArray();
                Db.Drafts.Add(draft); var sibling = WorkflowDefinitionDraftLayout.CreateFor(identities, id, records, presentation); sibling.TenantId = source.TenantId; EfDesignSupport.Stamp(sibling, Now); EfDesignSupport.SetLayout(Db, sibling, records, presentation); Db.DraftLayouts.Add(sibling); return DesignAtomicWriteStage<string>.Accepted(id);
            }, cancellationToken: ct);
            result = RequireOutcome(outcome, OperationKind, key);
            if (outcome.ShouldPublishPostCommitOutcome && deferredEvents is not null)
            {
                var persistedEntity = await Scoped(Db.Drafts.AsNoTracking(), x => x.TenantId).SingleAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(result), CancellationToken.None);
                EfDesignSupport.EnsureExactIdentity(result, persistedEntity.Id, "workflow draft clone publication lookup");
                var persisted = EfDesignSupport.MapDraft(serializer, persistedEntity);
                await deferredEvents.Publish(new DraftCreated(result, persisted.WorkflowDefinitionId, persisted.SourceVersionId), CancellationToken.None);
                await deferredEvents.Publish(new DraftValidated(persisted, errors), CancellationToken.None);
            }
        }
        finally
        {
            if (draftLock is not null) await draftLock.DisposeAsync();
        }
        return result;
    }
}

public sealed class EfAddWorkflowDefinitionVersionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IPayloadSerializer serializer, IIdentityGenerator identities, IDistributedLockProvider? lockProvider = null) : EfDesignCommand(db, access, atomic), IAddWorkflowDefinitionVersionCommand
{
    public async Task<WorkflowDefinitionVersionAdded> Execute(DesignOperationKey key, string definitionId, WorkflowDefinitionState state, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId); ArgumentNullException.ThrowIfNull(state); Serializer = serializer;
        if (lockProvider is null) throw new InvalidOperationException("Workflow version allocation requires a distributed lock provider.");
        await using var handle = await lockProvider.AcquireLockAsync(WorkflowDesignPersistenceLockKeys.DefinitionKey(definitionId), null, ct);
        string? attemptedVersion = null;
        try
        {
            return await ExecuteCore(key, definitionId, state, ct, version => attemptedVersion = version);
        }
        catch (DesignPersistenceException exception) when (IsSemanticVersionIdentityViolation(exception))
        {
            throw new WorkflowDefinitionVersionConflictException(definitionId, attemptedVersion ?? "automatic");
        }
        catch (Exception exception) when (IsSemanticVersionIdentityViolation(exception))
        {
            throw new WorkflowDefinitionVersionConflictException(definitionId, attemptedVersion ?? "automatic");
        }
    }
    private async Task<WorkflowDefinitionVersionAdded> ExecuteCore(DesignOperationKey key, string definitionId, WorkflowDefinitionState state, CancellationToken ct, Action<string>? onVersionAllocated = null)
    {
        var stateJson = EfDesignSupport.WriteState(serializer, state, "workflow.version.add.v1");
        string? allocatedVersion = null;
        var outcome = await Atomic.ExecuteAsync(key, "workflow.version.add.v1", new AddWorkflowDefinitionVersionRequestMaterial(definitionId, EfDesignSupport.StateHashValue(stateJson, "workflow.version.add.v1")), [DesignPersistenceUnitNames.Versions], async (_, token) =>
        {
            var definitionKey = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(definitionId));
            var definition = await Scoped(Db.Definitions.AsNoTracking(), x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == definitionKey, token) ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinition), definitionId);
            EfDesignSupport.EnsureDefinitionIdentity(definitionId, definition.Id, "workflow definition version allocation lookup");
            var actualDefinitionId = definition.Id;
            var version = allocatedVersion ?? throw new InvalidOperationException("Workflow version allocation did not complete before staging.");
            var row = new WorkflowDefinitionVersion(actualDefinitionId, version) { Id = identities.Generate(), TenantId = definition.TenantId, StateSource = stateJson, State = state, CreatedAt = Now, LastModifiedAt = Now };
            Db.Versions.Add(row);
            return DesignAtomicWriteStage<WorkflowDefinitionVersionAdded>.Accepted(new WorkflowDefinitionVersionAdded(actualDefinitionId, row.Id, version));
        }, beforeAttempt: async token =>
        {
            var definitionKey = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(definitionId));
            var definition = await Scoped(Db.Definitions.AsNoTracking(), x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == definitionKey, token) ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinition), definitionId);
            EfDesignSupport.EnsureDefinitionIdentity(definitionId, definition.Id, "workflow definition version allocation lookup");
            var actualDefinitionKey = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(definition.Id));
            var candidates = await Scoped(Db.Versions.AsNoTracking(), x => x.TenantId)
                .Where(x => x.DefinitionIdLookupHash == actualDefinitionKey)
                .OrderByDescending(x => x.SemVerSortKey)
                .ToListAsync(token);
            foreach (var candidate in candidates)
                EfDesignSupport.EnsureDefinitionIdentity(definition.Id, candidate.DefinitionId, "workflow definition version allocation lookup");
            var latest = candidates.FirstOrDefault();
            allocatedVersion = WorkflowVersionNumbering.NextMajor(latest?.Version);
            onVersionAllocated?.Invoke(allocatedVersion);
        }, cancellationToken: ct);
        return RequireOutcome(outcome, "workflow.version.add.v1", key);
    }
}

public sealed class EfMaterializeWorkflowDefinitionVersionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IPayloadSerializer serializer) : EfDesignCommand(db, access, atomic), IMaterializeWorkflowDefinitionVersionCommand
{
    public const string OperationKind = "workflow.version.materialize.v1";

    public async Task<WorkflowDefinitionVersionAdded> Execute(DesignOperationKey key, WorkflowDefinitionVersion version, CancellationToken ct = default) { ArgumentNullException.ThrowIfNull(version); version.TenantId = WriteTenant(version.TenantId); version.StateSource ??= EfDesignSupport.WriteState(serializer, version.State, OperationKind); EfDesignSupport.Stamp(version, Now); return await Atomic.ExecuteAsync(key, OperationKind, new MaterializeWorkflowDefinitionVersionRequestMaterial(version.DefinitionId, version.Id, version.Version, version.SourceDraftId, version.SourceCreatedAt, EfDesignSupport.StateHashValue(version.StateSource, OperationKind)), [DesignPersistenceUnitNames.Versions], async token => { var definitionKey = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(version.DefinitionId)); var definition = await Scoped(Db.Definitions.AsNoTracking(), x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == definitionKey, token) ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinition), version.DefinitionId); EfDesignSupport.EnsureDefinitionIdentity(version.DefinitionId, definition.Id, "workflow definition version materialization lookup"); var normalizedVersion = WorkflowDefinitionVersion.From(version, definition.Id); normalizedVersion.TenantId = definition.TenantId; normalizedVersion.CreatedAt = version.CreatedAt; normalizedVersion.LastModifiedAt = version.LastModifiedAt; normalizedVersion.StateSource = version.StateSource; Db.Versions.Add(normalizedVersion); await Task.CompletedTask; return new WorkflowDefinitionVersionAdded(normalizedVersion.DefinitionId, normalizedVersion.Id, normalizedVersion.Version); }, ct); }
}

public sealed class EfUpdateDraftCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IPayloadSerializer serializer, IActivityStructureService activityStructureService, IDistributedLockProvider? lockProvider = null, IInlineEventPublisher? inlineEvents = null, IDeferredEventPublisher? deferredEvents = null) : EfDesignCommand(db, access, atomic), IUpdateDraftCommand
{
    public async Task Execute(DesignOperationKey key, UpdateDraftRequest request, CancellationToken ct = default) { ArgumentNullException.ThrowIfNull(request); Serializer = serializer; var reachableNodeIds = CollectNodeIds(request.State.RootActivity); var normalized = request with { ActivityPresentation = ActivityPresentationRecord.NormalizeCollection(request.ActivityPresentation).Where(record => reachableNodeIds.Contains(record.NodeId)).ToArray() }; if (lockProvider is null) throw new InvalidOperationException("Workflow draft updates require a distributed lock provider."); await using var handle = await lockProvider.AcquireLockAsync(WorkflowDesignPersistenceLockKeys.DraftKey(request.DraftId), null, ct); await ExecuteCore(key, normalized, ct); }
    private HashSet<string> CollectNodeIds(ActivityNode? rootActivity)
    {
        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        if (rootActivity is null)
            return nodeIds;

        var stack = new Stack<ActivityNode>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        stack.Push(rootActivity);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!visited.Add(node.NodeId))
                continue;
            nodeIds.Add(node.NodeId);
            var ownership = activityStructureService.ProjectOwnership(node);
            nodeIds.UnionWith(ownership.AdditionalNodeIds);
            foreach (var child in ownership.Activities)
                stack.Push(child);
        }

        return nodeIds;
    }
    private async Task ExecuteCore(DesignOperationKey key, UpdateDraftRequest request, CancellationToken ct)
    {
        IReadOnlyList<ValidationError> errors = [];
        var stateJson = EfDesignSupport.WriteState(serializer, request.State, "workflow.draft.replace.v1");
        var outcome = await Atomic.ExecuteAsync(key, "workflow.draft.replace.v1", new UpdateDraftRequestMaterial(request.DraftId, EfDesignSupport.StateHashValue(stateJson, "workflow.draft.replace.v1"), EfDesignSupport.LayoutMaterial(request.Layout), EfDesignSupport.PresentationMaterial(request.ActivityPresentation ?? [])), [DesignPersistenceUnitNames.Drafts, DesignPersistenceUnitNames.DraftLayouts], async (_, token) =>
        {
            var row = await Scoped(Db.Drafts, x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(request.DraftId), token) ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinitionDraft), request.DraftId);
            EfDesignSupport.EnsureExactIdentity(request.DraftId, row.Id, "workflow draft update lookup");
            var source = row.Source ?? throw new InvalidOperationException("Workflow source storage is unavailable.");
            if (request.ExpectedRevision is { } expectedRevision)
            {
                // The caller can have read the draft through this same context, which then still holds that older read.
                await Db.Entry(source).ReloadAsync(token);
                if (source.Revision != expectedRevision)
                    throw new WorkflowDraftChangedException(row.Id);
            }
            row.State = request.State;
            // Preserve the domain command's locked mutation semantics; CAS is enforced by the shared row at commit.
            EfSourceRevisions.StageSave(Db, source, WorkflowSourceRevisions.Scope(row.TenantId), row.WorkflowDefinitionId, row.Id, source.Revision, row.Id, WorkflowSourceRevisions.Profile, stateJson);
            errors = inlineEvents is null ? [] : (await inlineEvents.DeriveValidationErrorsAsync(row, token)).ToArray();
            row.LastModifiedAt = Now;
            var layout = await Scoped(Db.DraftLayouts, x => x.TenantId).SingleOrDefaultAsync(x => x.WorkflowDefinitionDraftIdLookupHash == EfDesignSupport.LookupHash(request.DraftId), token);
            if (layout is not null)
                EfDesignSupport.EnsureExactIdentity(request.DraftId, layout.WorkflowDefinitionDraftId, "workflow draft layout update lookup");
            if (layout is null) { layout = WorkflowDefinitionDraftLayout.CreateFor(new SequentialIdentityGenerator(), request.DraftId, request.Layout, request.ActivityPresentation); layout.TenantId = row.TenantId; EfDesignSupport.Stamp(layout, Now); EfDesignSupport.SetLayout(Db, layout, request.Layout, request.ActivityPresentation); Db.DraftLayouts.Add(layout); }
            else { EfDesignSupport.SetLayout(Db, layout, request.Layout, request.ActivityPresentation); layout.LastModifiedAt = Now; }
            return DesignAtomicWriteStage<bool>.Accepted(true);
        }, cancellationToken: ct);
        RequireOutcome(outcome, "workflow.draft.replace.v1", key);
        if (outcome.ShouldPublishPostCommitOutcome && deferredEvents is not null)
        {
            var persistedEntity = await Scoped(Db.Drafts.AsNoTracking(), x => x.TenantId).SingleAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(request.DraftId), CancellationToken.None);
            EfDesignSupport.EnsureExactIdentity(request.DraftId, persistedEntity.Id, "workflow draft update publication lookup");
            var persisted = EfDesignSupport.MapDraft(serializer, persistedEntity);
            await deferredEvents.Publish(new DraftValidated(persisted, errors), CancellationToken.None);
        }
    }
}

public sealed class EfDiscardDraftCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IDistributedLockProvider? lockProvider = null, IDeferredEventPublisher? deferredEvents = null) : EfDesignCommand(db, access, atomic), IDiscardDraftCommand
{
    public const string OperationKind = "workflow.draft.discard.v1";

    public async Task Execute(DesignOperationKey key, string draftId, CancellationToken ct = default) { ArgumentException.ThrowIfNullOrWhiteSpace(draftId); if (lockProvider is null) throw new InvalidOperationException("Workflow draft discard requires a distributed lock provider."); await using var handle = await lockProvider.AcquireLockAsync(WorkflowDesignPersistenceLockKeys.DraftKey(draftId), null, ct); await ExecuteCore(key, draftId, ct); }
    private async Task ExecuteCore(DesignOperationKey key, string draftId, CancellationToken ct)
    {
        string? definitionId = null;
        var outcome = await Atomic.ExecuteAsync(key, OperationKind, new DiscardDraftRequestMaterial(draftId), [DesignPersistenceUnitNames.Drafts, DesignPersistenceUnitNames.DraftLayouts], async (_, token) =>
        {
            var row = await Scoped(Db.Drafts, x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(draftId), token);
            if (row is null)
                return DesignAtomicWriteStage<bool>.Accepted(false);
            EfDesignSupport.EnsureExactIdentity(draftId, row.Id, "workflow draft discard lookup");
            definitionId = row.WorkflowDefinitionId;
            Db.Drafts.Remove(row);
            return DesignAtomicWriteStage<bool>.Accepted(true);
        }, cancellationToken: ct);
        RequireOutcome(outcome, OperationKind, key);
        // The result intentionally remains a bool for compatibility with markers written by the
        // original EF implementation. Legacy replay has no definition id after the draft is gone,
        // so it cannot publish a duplicate discard event.
        if (outcome.ShouldPublishPostCommitOutcome && outcome.Value && definitionId is not null && deferredEvents is not null)
            await deferredEvents.Publish(new DraftDiscarded(draftId, definitionId), CancellationToken.None);
    }
}

public sealed class EfDeleteWorkflowDefinitionPermanentlyCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IDistributedLockProvider lockProvider, IEnumerable<IWorkflowDefinitionPermanentDeletionGuard>? guards = null) : EfDesignCommand(db, access, atomic), IDeleteWorkflowDefinitionPermanentlyCommand
{
    public const string OperationKind = "workflow.definition.permanent-delete.v1";

    public async Task Execute(DesignOperationKey key, string definitionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId);
        var allGuards = (guards ?? []).ToArray();
        await lockProvider.RunUnderLockAsync(WorkflowDesignPersistenceLockKeys.DefinitionKey(definitionId), lockToken => Atomic.ExecuteAsync(
            key, OperationKind, new PermanentDeleteRequestMaterial(definitionId),
            [DesignPersistenceUnitNames.Definitions, DesignPersistenceUnitNames.Drafts, DesignPersistenceUnitNames.Versions,
                DesignPersistenceUnitNames.DraftLayouts, DesignPersistenceUnitNames.VersionLayouts], async token =>
            {
                if (!allGuards.OfType<IWorkflowDefinitionPublicationDeletionGuard>().Any())
                    throw new PermanentDeletionUnavailableException(definitionId);
                var idKey = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(definitionId));
                var row = await Scoped(Db.Definitions, x => x.TenantId).SingleOrDefaultAsync(x => x.IdLookupHash == idKey, token)
                    ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinition), definitionId);
                EfDesignSupport.EnsureDefinitionIdentity(definitionId, row.Id, "workflow definition permanent deletion lookup");
                if (row.DeletedAt is null)
                    throw new WorkflowDefinitionNotSoftDeletedException(row.Id);
                foreach (var guard in allGuards)
                    await guard.EnsureCanDeleteAsync(row.Id, token);

                await RetireReconciliationMarkersAsync(row, token);
                await Scoped(Db.Drafts, x => x.TenantId).Where(x => x.WorkflowDefinitionIdLookupHash == row.IdLookupHash).LoadAsync(token);
                Db.Definitions.Remove(row);
                return true;
            }, lockToken), ct);
    }

    private async Task RetireReconciliationMarkersAsync(WorkflowDefinition row, CancellationToken ct)
    {
        var versionSortKeys = await Scoped(Db.Versions.AsNoTracking(), x => x.TenantId)
            .Where(x => x.DefinitionIdLookupHash == row.IdLookupHash)
            .Select(x => x.SemVerSortKey)
            .ToListAsync(ct);
        await EfReconciliationMarkers.RetireDefinitionAsync(Db, Access, row.Id, ct);
        await EfReconciliationMarkers.RetireVersionsAsync(Db, Access, row.Id, versionSortKeys, ct);
    }
}

public sealed class EfPromoteDraftToVersionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IPayloadSerializer serializer, IIdentityGenerator identities, IWorkflowDefinitionVersionStore versionStore, IWorkflowDefinitionVersionLayoutStore versionLayoutStore, IDistributedLockProvider? lockProvider = null, IInlineEventPublisher? inlineEvents = null) : EfDesignCommand(db, access, atomic), IPromoteDraftToVersionCommand
{
    public async Task<string> Execute(DesignOperationKey key, string draftId, string? requestedVersion, string expectedStateHash, string? restoredFromVersion, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedStateHash);
        Serializer = serializer;
        if (lockProvider is null)
            throw new InvalidOperationException("Workflow draft promotion requires a distributed lock provider.");

        var normalizedRequestedVersion = requestedVersion?.Trim();
        IDistributedSynchronizationHandle? draftLock = null;
        IDistributedSynchronizationHandle? definitionLock = null;
        try
        {
            var result = await Atomic.ExecuteAsync(
                key,
                "workflow.draft.promote.v1",
                new PromoteDraftRequestMaterial(
                    draftId,
                    normalizedRequestedVersion is null ? "automatic" : "exact",
                    normalizedRequestedVersion,
                    restoredFromVersion),
                [DesignPersistenceUnitNames.Versions, DesignPersistenceUnitNames.VersionLayouts],
                async (_, token) =>
                {
                    var draft = await Scoped(Db.Drafts.AsNoTracking(), x => x.TenantId)
                        .SingleOrDefaultAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(draftId), token)
                        ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinitionDraft), draftId);
                    EfDesignSupport.EnsureExactIdentity(draftId, draft.Id, "workflow draft promotion lookup");
                    // Storage integrity, not a rule: promote only the content the caller read. The draft row has no
                    // concurrency token, so its content hash is the compare-and-set operand.
                    if (!StringComparer.Ordinal.Equals(WorkflowDraftStateHash.Compute(draft.StateSource), expectedStateHash))
                        throw new WorkflowDraftChangedException(draftId);
                    draft = EfDesignSupport.MapDraft(serializer, draft);
                    if (inlineEvents is not null)
                    {
                        var errors = await inlineEvents.DeriveValidationErrorsAsync(draft, token);
                        var blocking = errors
                            .Where(error => !string.Equals(error.Severity, ValidationSeverities.Warning, StringComparison.Ordinal))
                            .ToArray();
                        if (blocking.Length > 0)
                            throw new DraftHasValidationErrorsException(draftId, blocking);
                    }

                    var draftLayout = await Scoped(Db.DraftLayouts, x => x.TenantId)
                        .SingleOrDefaultAsync(x => x.WorkflowDefinitionDraftIdLookupHash == EfDesignSupport.LookupHash(draft.Id), token);
                    if (draftLayout is not null)
                        EfDesignSupport.EnsureExactIdentity(draft.Id, draftLayout.WorkflowDefinitionDraftId, "workflow draft layout promotion lookup");
                    var content = new DraftWithLayout(draft,
                        EfDesignSupport.ReadLayout(draftLayout?.RecordsJson),
                        EfDesignSupport.ReadPresentation(draftLayout?.ActivityPresentationJson));

                    var assessment = await WorkflowPromotionAssessor.AssessAsync(content, normalizedRequestedVersion, versionStore, versionLayoutStore, token);
                    if (assessment.ExistingVersionId is { } existingVersionId)
                        return DesignAtomicWriteStage<string>.Accepted(existingVersionId);
                    ThrowIfRejected(assessment, draft.WorkflowDefinitionId);

                    var row = new WorkflowDefinitionVersion(draft.WorkflowDefinitionId, assessment.ResolvedVersion!)
                    {
                        Id = identities.Generate(),
                        TenantId = draft.TenantId,
                        SourceDraftId = draft.Id,
                        RestoredFromVersion = restoredFromVersion,
                        StateSource = draft.StateSource,
                        State = draft.State,
                        CreatedAt = Now,
                        LastModifiedAt = Now
                    };
                    var layout = new WorkflowDefinitionVersionLayout
                    {
                        Id = identities.Generate(),
                        TenantId = draft.TenantId,
                        WorkflowDefinitionVersionId = row.Id,
                        CreatedAt = Now,
                        LastModifiedAt = Now,
                        Records = content.Layout,
                        ActivityPresentation = content.ActivityPresentation
                    };
                    Db.Versions.Add(row);
                    EfDesignSupport.SetLayout(Db, layout, content.Layout, content.ActivityPresentation);
                    Db.VersionLayouts.Add(layout);
                    return DesignAtomicWriteStage<string>.Accepted(row.Id);
                },
                beforeAttempt: async token =>
                {
                    if (definitionLock is not null)
                    {
                        await definitionLock.DisposeAsync();
                        definitionLock = null;
                    }
                    if (draftLock is not null)
                    {
                        await draftLock.DisposeAsync();
                        draftLock = null;
                    }
                    draftLock = await lockProvider.AcquireLockAsync(
                        WorkflowDesignPersistenceLockKeys.DraftKey(draftId), null, token);
                    var draft = await Scoped(Db.Drafts.AsNoTracking(), x => x.TenantId)
                        .SingleOrDefaultAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(draftId), token)
                        ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinitionDraft), draftId);
                    EfDesignSupport.EnsureExactIdentity(draftId, draft.Id, "workflow draft promotion lock lookup");
                    definitionLock = await lockProvider.AcquireLockAsync(
                        WorkflowDesignPersistenceLockKeys.DefinitionKey(draft.WorkflowDefinitionId), null, token);
                },
                cancellationToken: ct);

            if (result.Status == DesignAtomicWriteStatus.Conflict)
                throw new WorkflowPromotionOperationConflictException(
                    $"Workflow promotion operation '{key.Value}' was previously recorded with different request material.");
            return result.Value!;
        }
        catch (DesignPersistenceException exception) when (IsSemanticVersionIdentityViolation(exception))
        {
            throw new WorkflowDefinitionVersionConflictException(
                draftId,
                normalizedRequestedVersion ?? "automatic");
        }
        catch (Exception exception) when (IsSemanticVersionIdentityViolation(exception))
        {
            throw new WorkflowDefinitionVersionConflictException(
                draftId,
                normalizedRequestedVersion ?? "automatic");
        }
        finally
        {
            try
            {
                if (definitionLock is not null)
                    await definitionLock.DisposeAsync();
            }
            finally
            {
                if (draftLock is not null)
                    await draftLock.DisposeAsync();
            }
        }

        static void ThrowIfRejected(WorkflowPromotionVersionAssessment assessment, string definitionId)
        {
            if (assessment.IsReady)
                return;

            var issue = assessment.Issues.Single();
            if (issue.Code == "version-conflict")
                throw new WorkflowDefinitionVersionConflictException(
                    definitionId,
                    assessment.RequestedVersion ?? assessment.ResolvedVersion ?? "automatic");

            throw new WorkflowVersionSelectionException(issue.Code, issue.Message);
        }
    }
}

public sealed class EfSubmitWorkflowDefinitionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, IDesignAtomicWriter atomic, IPayloadSerializer serializer, IIdentityGenerator identities, IActivityStructureService activityStructureService, IInlineEventPublisher? inlineEvents = null) : EfDesignCommand(db, access, atomic), ISubmitWorkflowDefinitionCommand
{
    public async Task<SubmittedWorkflowDefinition> Execute(DesignOperationKey key, string name, string? description, WorkflowDefinitionState state, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(state);
        var tenant = Access.Current.Scope?.Value;
        var definition = new WorkflowDefinition { Id = identities.Generate(), TenantId = tenant, Name = name, Description = description, CreatedAt = Now, LastModifiedAt = Now };
        var draft = Draft(identities.Generate(), definition.Id, tenant, state);
        draft.StateSource = EfDesignSupport.WriteState(serializer, state, "workflow.definition.submit.v1");
        var draftLayout = WorkflowDefinitionDraftLayout.CreateFor(identities, draft.Id);
        draftLayout.TenantId = tenant;
        EfDesignSupport.Stamp(draftLayout, Now);
        var version = new WorkflowDefinitionVersion(definition.Id, "1.0.0") { Id = identities.Generate(), TenantId = tenant, StateSource = draft.StateSource, State = state, CreatedAt = Now, LastModifiedAt = Now };
        var layout = new WorkflowDefinitionVersionLayout { Id = identities.Generate(), TenantId = tenant, WorkflowDefinitionVersionId = version.Id, CreatedAt = Now, LastModifiedAt = Now, Records = [], ActivityPresentation = [] };
        var result = await Atomic.ExecuteAsync<SubmittedWorkflowDefinition>(
            key,
            "workflow.definition.submit.v1",
            new SubmitWorkflowDefinitionRequestMaterial(name, description, EfDesignSupport.StateHashValue(draft.StateSource!, "workflow.definition.submit.v1")),
            [DesignPersistenceUnitNames.Definitions, DesignPersistenceUnitNames.Drafts, DesignPersistenceUnitNames.DraftLayouts, DesignPersistenceUnitNames.Versions, DesignPersistenceUnitNames.VersionLayouts],
            async (_, token) =>
            {
                // Submit creates an immutable version directly, so it has the same validation precondition as
                // promotion. Validate inside the atomic stage: a committed replay keeps its original result,
                // while a refusal writes neither authored rows nor an operation marker.
                if (inlineEvents is not null)
                {
                    var errors = await inlineEvents.DeriveValidationErrorsAsync(draft, token);
                    var blocking = errors
                        .Where(error => !string.Equals(error.Severity, ValidationSeverities.Warning, StringComparison.Ordinal))
                        .ToArray();
                    if (blocking.Length > 0)
                        throw new DraftHasValidationErrorsException(draft.Id, blocking);
                }

                Db.Definitions.Add(definition);
                Db.Drafts.Add(draft);
                EfDesignSupport.SetLayout(Db, draftLayout, [], []);
                Db.DraftLayouts.Add(draftLayout);
                Db.Versions.Add(version);
                EfDesignSupport.SetLayout(Db, layout, [], []);
                Db.VersionLayouts.Add(layout);
                return DesignAtomicWriteStage<SubmittedWorkflowDefinition>.Accepted(
                    new SubmittedWorkflowDefinition(definition.Id, draft.Id, version.Id));
            },
            beforeAttempt: token =>
            {
                token.ThrowIfCancellationRequested();
                SubmittedActivityTreeValidator.Validate(state.RootActivity, activityStructureService);
                return Task.CompletedTask;
            },
            cancellationToken: ct);
        return RequireOutcome(result, "workflow.definition.submit.v1", key);
    }
}

internal sealed class SequentialIdentityGenerator : IIdentityGenerator
{
    public string Generate() => Guid.NewGuid().ToString("N");
}

internal sealed record CreateWorkflowDefinitionRequestMaterial(
    string Name,
    string? Description,
    DateTimeOffset? DeletedAt,
    string? DeletedReason,
    bool IsSourceOwned,
    string? SourceVersionId,
    JsonElement StateJson,
    IReadOnlyCollection<DesignLayoutMaterial> Layout,
    IReadOnlyCollection<DesignActivityPresentationMaterial> ActivityPresentation);

/// <summary>
/// What a definition materialization asks for, and so what its fingerprint covers. Whether the definition is deleted
/// is part of it, but not when: a source marks a definition deleted without a time, so each node stamps its own clock,
/// and the time would make two nodes' requests for one definition conflict (#2189). A replay keeps the deletion time
/// of the request that committed. Markers written before this change fingerprint the time instead. No new request is
/// compared with one of those once it is stored, because the reconciler materializes only a definition it found missing,
/// and the permanent delete, the one thing that removes a definition, retires its materialization marker with it. Only a
/// node on the previous release racing a new node for the same definition can still conflict, once.
/// </summary>
internal sealed record MaterializeWorkflowDefinitionRequestMaterial(
    string DefinitionId,
    string Name,
    string? Description,
    bool Deleted,
    string? DeletedReason,
    bool IsSourceOwned);

internal sealed record SaveWorkflowDefinitionRequestMaterial(
    string DefinitionId,
    string Name,
    string? Description,
    DateTimeOffset? DeletedAt,
    string? DeletedReason,
    bool IsSourceOwned);

internal sealed record CreateDraftRequestMaterial(
    string WorkflowDefinitionId,
    JsonElement StateJson,
    IReadOnlyCollection<DesignLayoutMaterial> Layout,
    string? SourceVersionId);

internal sealed record CloneDraftRequestMaterial(string SourceVersionId);

internal sealed record AddWorkflowDefinitionVersionRequestMaterial(
    string DefinitionId,
    JsonElement StateJson);

internal sealed record MaterializeWorkflowDefinitionVersionRequestMaterial(
    string DefinitionId,
    string VersionId,
    string Version,
    string? SourceDraftId,
    DateTimeOffset? SourceCreatedAt,
    JsonElement StateJson);

internal sealed record UpdateDraftRequestMaterial(
    string DraftId,
    JsonElement StateJson,
    IReadOnlyCollection<DesignLayoutMaterial> Layout,
    IReadOnlyCollection<DesignActivityPresentationMaterial> ActivityPresentation);

internal sealed record DiscardDraftRequestMaterial(string DraftId);

internal sealed record PermanentDeleteRequestMaterial(string DefinitionId);

internal sealed record PromoteDraftRequestMaterial(
    string DraftId,
    string AssignmentMode,
    string? RequestedVersion,
    string? RestoredFromVersion);

internal sealed record SubmitWorkflowDefinitionRequestMaterial(
    string Name,
    string? Description,
    JsonElement StateJson);
