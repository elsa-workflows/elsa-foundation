using System.Text.Json;
using Elsa.Events.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Exceptions;
using Elsa.Primitives.Versioning;
using Elsa.Serialization.Testing;
using Elsa.Testing;
using Elsa.Workflows.Design.Api.Endpoints.Versions;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Services;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Commands;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DeleteEndpoint = Elsa.Workflows.Design.Api.Endpoints.Versions.Delete.Endpoint;
using ListEndpoint = Elsa.Workflows.Design.Api.Endpoints.Versions.List.Endpoint;
using PreflightEndpoint = Elsa.Workflows.Design.Api.Endpoints.Drafts.PromotionPreflight.Endpoint;
using PromoteEndpoint = Elsa.Workflows.Design.Api.Endpoints.Drafts.Promote.Endpoint;
using RestoreEndpoint = Elsa.Workflows.Design.Api.Endpoints.Versions.Restore.Endpoint;

namespace Elsa.Workflows.Design.Tests.Infrastructure;

// Shared by the SQLite tests and the native provider tests, which link this file.

/// <summary>Saves, restores and deletes workflow versions through the endpoints, on one provider's database.</summary>
internal sealed class VersionManagementScenarios
{
    private static readonly WorkflowDefinitionState Old = State("send-mail"), Latest = State("send-letter"), Edited = State("send-fax");
    private readonly Func<WorkflowsDesignDbContext> _createContext;
    private readonly FixedAccess _access = new(PersistenceAccessContext.Scoped(new PersistenceScope($"tenant-{Guid.NewGuid():N}")));
    private readonly string _definitionId = $"orders-{Guid.NewGuid():N}";
    private readonly InMemoryDistributedLockProvider _locks = new();

    private VersionManagementScenarios(Func<WorkflowsDesignDbContext> createContext) => _createContext = createContext;

    /// <summary>The old content becomes a new version and the draft. Changes in the draft are only lost when the caller confirms it.</summary>
    public static async Task RestoreAsync(Func<WorkflowsDesignDbContext> createContext)
    {
        var workflow = new VersionManagementScenarios(createContext);
        var (old, latest) = await workflow.CreateVersionsAsync();

        // Without a draft there is nothing to lose.
        var restored = await workflow.RestoreAsync(old);
        Assert.Equal("3.0.0", restored.Version);
        Assert.Equal("send-mail", restored.State.RootActivity!.NodeId);
        Assert.Equal(10, Assert.Single(restored.Layout).X);
        Assert.Equal("send-mail", await workflow.ReadDraftAsync());

        // The draft equals the latest version, so there is still nothing to lose.
        Assert.Equal("4.0.0", (await workflow.RestoreAsync(latest)).Version);
        Assert.Equal("send-letter", await workflow.ReadDraftAsync());

        // Moving an activity is a change too.
        foreach (var (state, x) in new[] { (Edited, 20d), (Latest, 21d) })
        {
            await workflow.SaveDraftAsync(state, x);
            var refusal = await Assert.ThrowsAnyAsync<Exception>(() => workflow.RestoreAsync(old));
            Assert.Contains("changes that are not saved as a version", refusal.Message, StringComparison.Ordinal);
            Assert.Equal(state.RootActivity!.NodeId, await workflow.ReadDraftAsync());
        }
        Assert.Equal(["1.0.0", "2.0.0", "3.0.0", "4.0.0"], await workflow.ListVersionsAsync());

        // A change that someone else saves while the restore runs is not lost either.
        await workflow.SaveDraftAsync(Latest, 10);
        await Assert.ThrowsAsync<WorkflowDraftChangedException>(() => workflow.RestoreAsync(old, meanwhile: () => workflow.SaveDraftAsync(Edited, 20)));
        Assert.Equal("send-fax", await workflow.ReadDraftAsync());
        Assert.Equal(["1.0.0", "2.0.0", "3.0.0", "4.0.0"], await workflow.ListVersionsAsync());

        // A repeated request finds its own result.
        var key = $"restore-{Guid.NewGuid():N}";
        var replaced = await workflow.RestoreAsync(old, replaceDraftChanges: true, key);
        Assert.Equal("5.0.0", replaced.Version);
        Assert.Equal(replaced.Id, (await workflow.RestoreAsync(old, replaceDraftChanges: true, key)).Id);
        Assert.Equal("send-mail", await workflow.ReadDraftAsync());
        Assert.Equal(["1.0.0", "2.0.0", "3.0.0", "4.0.0", "5.0.0"], await workflow.ListVersionsAsync());

        // A restored version keeps saying where it came from after that version is deleted.
        await workflow.DeleteAsync(old, new Guard(_ => { }));
        await workflow.SaveDraftAsync(Edited, 10);
        await workflow.PromoteAsync();
        Assert.Equal([("2.0.0", null), ("3.0.0", "1.0.0"), ("4.0.0", "2.0.0"), ("5.0.0", "1.0.0"), ("6.0.0", null)], await workflow.ListOriginsAsync());
    }

    /// <summary>
    /// A draft that equals the latest version is that version already, so promoting it saves nothing. The preflight
    /// announces what the promotion does.
    /// </summary>
    public static async Task PromoteAsync(Func<WorkflowsDesignDbContext> createContext)
    {
        var workflow = new VersionManagementScenarios(createContext);
        var (old, _) = await workflow.CreateVersionsAsync();
        var restored = await workflow.RestoreAsync(old);

        Assert.Equal((restored.Id, "3.0.0"), await workflow.PromoteAsync());
        // Restoring what the latest version holds already leaves it the latest.
        Assert.Equal(restored.Id, (await workflow.RestoreAsync(old)).Id);
        // An older version is not the latest, also with the content of the draft.
        await workflow.SaveDraftAsync(Latest, 10);
        Assert.Equal("4.0.0", (await workflow.PromoteAsync()).Version);
        // Moving an activity is a change too.
        await workflow.SaveDraftAsync(Latest, 20);
        Assert.Equal("5.0.0", (await workflow.PromoteAsync()).Version);
        // So is naming one.
        await workflow.SaveDraftAsync(Latest, 20, "Letter to the customer");
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => workflow.RestoreAsync(old));
        Assert.Contains("changes that are not saved as a version", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("6.0.0", (await workflow.PromoteAsync()).Version);
        // Someone who asks for a version number gets that version.
        Assert.Equal("6.1.0", (await workflow.PromoteAsync("6.1.0")).Version);
        Assert.Equal(["1.0.0", "2.0.0", "3.0.0", "4.0.0", "5.0.0", "6.0.0", "6.1.0"], await workflow.ListVersionsAsync());
    }

    /// <summary>
    /// The latest version and a version that is in use stay. Another one goes with its layout and with the mark that its
    /// source imported it, so the source can import it again once the whole workflow is deleted too.
    /// </summary>
    public static async Task DeleteAsync(Func<WorkflowsDesignDbContext> createContext)
    {
        var workflow = new VersionManagementScenarios(createContext);
        var (old, latest) = await workflow.CreateVersionsAsync();
        var asked = new List<string>();
        var unused = new Guard(version => asked.Add(version.Version));

        var refusal = await Assert.ThrowsAsync<WorkflowVersionInUseException>(() => workflow.DeleteAsync(latest, unused));
        Assert.Contains("latest version", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(asked);
        await Assert.ThrowsAsync<WorkflowVersionInUseException>(() =>
            workflow.DeleteAsync(old, new Guard(version => throw new WorkflowVersionInUseException(version.Id, "in use"))));
        // A publish that is under way finishes first, and only then is the question asked whether the version is in use.
        var publish = await workflow._locks.AcquireLockAsync(WorkflowDesignPersistenceLockKeys.DefinitionKey(workflow._definitionId));
        var question = new TaskCompletionSource();
        var waiting = workflow.DeleteAsync(old, new Guard(version =>
        {
            question.TrySetResult();
            throw new WorkflowVersionInUseException(version.Id, "in use");
        }));
        await Assert.ThrowsAsync<TimeoutException>(() => question.Task.WaitAsync(TimeSpan.FromMilliseconds(500)));
        await publish.DisposeAsync();
        await Assert.ThrowsAsync<WorkflowVersionInUseException>(() => waiting);
        // Nothing can tell whether the version is in use.
        await Assert.ThrowsAsync<WorkflowVersionDeletionUnavailableException>(() => workflow.DeleteAsync(old, guard: null));
        Assert.Equal(["1.0.0", "2.0.0"], await workflow.ListVersionsAsync());

        var key = $"delete-{Guid.NewGuid():N}";
        await workflow.DeleteAsync(old, unused, key);
        // A repeated request finds its own result.
        await workflow.DeleteAsync(old, unused, key);
        await Assert.ThrowsAsync<EntityNotFoundException>(() => workflow.DeleteAsync(old, unused));
        Assert.Equal(["1.0.0"], asked);
        Assert.Equal(["2.0.0"], await workflow.ListVersionsAsync());
        await using (var context = createContext())
            Assert.Equal([latest], await context.VersionLayouts.Where(layout => layout.TenantId == workflow.Tenant)
                .Select(layout => layout.WorkflowDefinitionVersionId).ToListAsync());

        await workflow.DeleteDefinitionAsync();
        await workflow.ImportDefinitionAsync();
        await workflow.ImportOldVersionAsync($"imported-again-{Guid.NewGuid():N}");
        Assert.Equal(["1.0.0"], await workflow.ListVersionsAsync());
    }

    private string Tenant => _access.Current.Scope!.Value;

    /// <summary>Version 1.0.0 comes from a source, like the reconciler writes it. Version 2.0.0 is newer.</summary>
    private async Task<(string Old, string Latest)> CreateVersionsAsync()
    {
        var (old, latest) = ($"old-{Guid.NewGuid():N}", $"latest-{Guid.NewGuid():N}");
        await using (var context = _createContext())
            await context.Database.EnsureCreatedAsync();
        await ImportDefinitionAsync();
        await ImportOldVersionAsync(old);
        await using (var context = _createContext())
        {
            context.Versions.Add(new WorkflowDefinitionVersion(_definitionId, "2.0.0", SerializationServices.PayloadSerializer().Serialize(Latest)) { Id = latest, TenantId = Tenant });
            foreach (var (version, state) in new[] { (old, Old), (latest, Latest) })
                context.VersionLayouts.Add(new()
                {
                    Id = $"layout-{version}", TenantId = Tenant, WorkflowDefinitionVersionId = version,
                    RecordsJson = JsonSerializer.Serialize(Layout(state, 10), JsonSerializerOptions.Web)
                });
            await context.SaveChangesAsync();
        }
        return (old, latest);
    }

    private async Task ImportDefinitionAsync()
    {
        await using var context = _createContext();
        await new EfMaterializeWorkflowDefinitionCommand(context, _access, new EfDesignAtomicWriter(context, _access)).Execute(
            WorkflowReconciliationOperationKeys.Definition(_definitionId), new WorkflowDefinition { Id = _definitionId, Name = "Orders" });
    }

    private async Task DeleteDefinitionAsync()
    {
        await using var context = _createContext();
        var writer = new EfDesignAtomicWriter(context, _access);
        await new EfSaveWorkflowDefinitionCommand(context, _access, writer).Execute(new DesignOperationKey($"soft-delete-{Guid.NewGuid():N}"),
            new WorkflowDefinition { Id = _definitionId, Name = "Orders", DeletedAt = DateTimeOffset.UtcNow });
        await new EfDeleteWorkflowDefinitionPermanentlyCommand(context, _access, writer, _locks, [new NeverPublishedGuard()])
            .Execute(new DesignOperationKey($"permanent-delete-{Guid.NewGuid():N}"), _definitionId);
    }

    private async Task ImportOldVersionAsync(string versionId)
    {
        await using var context = _createContext();
        await new EfMaterializeWorkflowDefinitionVersionCommand(context, _access, new EfDesignAtomicWriter(context, _access), SerializationServices.PayloadSerializer())
            .Execute(WorkflowReconciliationOperationKeys.Version(_definitionId, SemVer.ToSortKey("1.0.0")),
                new WorkflowDefinitionVersion(_definitionId, "1.0.0") { Id = versionId, State = Old });
    }

    private async Task<WorkflowDefinitionVersionDetailsView> RestoreAsync(string versionId, bool replaceDraftChanges = false, string? operationKey = null, Func<Task>? meanwhile = null)
    {
        await using var context = _createContext();
        var serializer = SerializationServices.PayloadSerializer();
        var writer = new EfDesignAtomicWriter(context, _access);
        var identities = new TestIdentityGenerator();
        var versions = Versions(context);
        var layouts = new EfWorkflowDefinitionVersionLayoutStore(context, _access);
        return await new RestoreEndpoint(
            new WorkflowVersionDetailsReader(versions, layouts),
            versions,
            layouts,
            new EfWorkflowDefinitionDraftStore(context, serializer, _access),
            new EfCloneDraftFromVersionCommand(context, _access, writer, identities, serializer, _locks),
            new UpdatesAfter(meanwhile, UpdateDraft(context)),
            new EfPromoteDraftToVersionCommand(context, _access, writer, serializer, identities, versions, layouts, _locks),
            new NoCredentialLiterals(),
            [new AllowsEveryone()]).HandleAsync(new(operationKey, versionId, replaceDraftChanges), CancellationToken.None);
    }

    private async Task<(string Id, string Version)> PromoteAsync(string? requestedVersion = null)
    {
        await using var context = _createContext();
        var serializer = SerializationServices.PayloadSerializer();
        var drafts = new EfWorkflowDefinitionDraftStore(context, serializer, _access);
        var (versions, layouts) = (Versions(context), new EfWorkflowDefinitionVersionLayoutStore(context, _access));
        var draft = (await drafts.FindByWorkflowDefinitionIdAsync(_definitionId))!;
        var before = await ListVersionsAsync();
        var announced = await new PreflightEndpoint(drafts, versions, layouts, new NoValidations())
            .HandleAsync(new(draft.Id, requestedVersion), CancellationToken.None);
        var version = await new PromoteEndpoint(
            drafts,
            new EfPromoteDraftToVersionCommand(context, _access, new EfDesignAtomicWriter(context, _access), serializer, new TestIdentityGenerator(), versions, layouts, _locks),
            new WorkflowVersionDetailsReader(versions, layouts),
            new NoCredentialLiterals()).HandleAsync(new($"promote-{Guid.NewGuid():N}", draft.Id, requestedVersion), CancellationToken.None);
        Assert.Equal(version.Version, announced.ResolvedVersion);
        Assert.Equal(before.Contains(version.Version) ? version.Id : null, announced.ExistingVersionId);
        return (version.Id, version.Version);
    }

    private async Task DeleteAsync(string versionId, IWorkflowVersionDeletionGuard? guard, string? operationKey = null)
    {
        await using var context = _createContext();
        await new DeleteEndpoint(Versions(context),
            new EfDeleteWorkflowDefinitionVersionCommand(context, _access, new EfDesignAtomicWriter(context, _access), _locks, guard),
            [new AllowsEveryone()]).HandleAsync(new(operationKey, versionId), CancellationToken.None);
    }

    private async Task SaveDraftAsync(WorkflowDefinitionState state, double x, string? displayName = null)
    {
        await using var context = _createContext();
        var draft = await new EfWorkflowDefinitionDraftStore(context, SerializationServices.PayloadSerializer(), _access).FindByWorkflowDefinitionIdAsync(_definitionId);
        await UpdateDraft(context).Execute(new DesignOperationKey($"save-{Guid.NewGuid():N}"), new UpdateDraftRequest(draft!.Id, state, Layout(state, x),
            [new(state.RootActivity!.NodeId, displayName)]));
    }

    private async Task<string> ReadDraftAsync()
    {
        await using var context = _createContext();
        var draft = await new EfWorkflowDefinitionDraftStore(context, SerializationServices.PayloadSerializer(), _access).FindByWorkflowDefinitionIdAsync(_definitionId);
        return draft!.State.RootActivity!.NodeId;
    }

    private async Task<IEnumerable<string>> ListVersionsAsync()
    {
        await using var context = _createContext();
        return (await Versions(context).ListByDefinitionAsync(_definitionId)).Select(version => version.Version).Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<IEnumerable<(string Version, string? RestoredFromVersion)>> ListOriginsAsync()
    {
        await using var context = _createContext();
        return (await new ListEndpoint(Versions(context)).HandleAsync(new(_definitionId), CancellationToken.None))
            .Select(version => (version.Version, version.RestoredFromVersion)).ToArray();
    }

    private EfWorkflowDefinitionVersionStore Versions(WorkflowsDesignDbContext context) =>
        new(context, SerializationServices.PayloadSerializer(), new EfWorkflowDefinitionStore(context, _access), _access);

    private EfUpdateDraftCommand UpdateDraft(WorkflowsDesignDbContext context) =>
        new(context, _access, new EfDesignAtomicWriter(context, _access), SerializationServices.PayloadSerializer(), new DefaultActivityStructureService([]), _locks);

    private static WorkflowDefinitionState State(string nodeId) => new([], new ActivityNode(nodeId, "activity-1", [], []), [], [], null);

    private static DesignMetadataRecord[] Layout(WorkflowDefinitionState state, double x) => [new(state.RootActivity!.NodeId, x, 5)];

    /// <summary>Stands in for the Publishing module, which knows where a version is in use.</summary>
    private sealed class Guard(Action<WorkflowDefinitionVersion> check) : IWorkflowVersionDeletionGuard
    {
        public Task EnsureCanDeleteAsync(WorkflowDefinitionVersion version, CancellationToken cancellationToken = default)
        {
            check(version);
            return Task.CompletedTask;
        }
    }

    /// <summary>Lets something else happen between the check of the draft and its update.</summary>
    private sealed class UpdatesAfter(Func<Task>? meanwhile, IUpdateDraftCommand inner) : IUpdateDraftCommand
    {
        public async Task Execute(DesignOperationKey operationKey, UpdateDraftRequest request, CancellationToken cancellationToken = default)
        {
            if (meanwhile is not null) await meanwhile();
            await inner.Execute(operationKey, request, cancellationToken);
        }
    }

    private sealed class NoValidations : IInlineEventPublisher
    {
        public Task Publish(IEvent @event, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoCredentialLiterals : ICredentialLiteralValidator
    {
        public ValueTask<IReadOnlyList<ValidationError>> Validate(WorkflowDefinitionState state, CancellationToken cancellationToken) => new([]);
    }

    private sealed class AllowsEveryone : IWorkflowDefinitionAuthorizer
    {
        public ValueTask<bool> CanReadAsync(string definitionId, CancellationToken cancellationToken = default) => new(true);
        public ValueTask<bool> CanManageAsync(string definitionId, CancellationToken cancellationToken = default) => new(true);
    }
}
