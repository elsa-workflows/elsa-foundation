using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Filters;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;

namespace Elsa.Workflows.Publishing.Tests;

public sealed class WorkflowVersionDeletionGuardTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly WorkflowExecutable Child = Executable("invoice-v1"), NewChild = Executable("invoice-v2");
    private readonly InMemoryWorkflowActivationAuthority _slots = new();
    private readonly InMemoryWorkflowExecutableSourceReferenceStore _references = new();
    private readonly InMemoryWorkflowExecutableStore _executables = new();
    private readonly Runs _runs = new();

    [Fact]
    public async Task A_version_is_free_once_another_one_is_published_and_its_runs_are_finished()
    {
        await PublishAsync("invoice", "1.0.0", Child);
        Assert.Contains("is published", await RefusalAsync("1.0.0"), StringComparison.Ordinal);

        await PublishAsync("invoice", "2.0.0", NewChild);
        _runs.Add("invoice", new(Child.Identity.ArtifactId, "invoice:1.0.0"));
        Assert.Contains("runs that are not finished", await RefusalAsync("1.0.0"), StringComparison.Ordinal);

        _runs.Clear();
        await CheckAsync("1.0.0");
        // It was never published.
        await CheckAsync("1.5.0");
    }

    [Fact]
    public async Task The_version_that_was_unpublished_last_is_refused_until_another_one_is_published()
    {
        await PublishAsync("invoice", "1.0.0", Child);
        await UnpublishAsync("invoice");
        Assert.Contains("can still be restored", await RefusalAsync("1.0.0"), StringComparison.Ordinal);

        await PublishAsync("invoice", "2.0.0", NewChild);
        await CheckAsync("1.0.0");
    }

    /// <summary>What an interrupted unpublish leaves: the slot can switch back on.</summary>
    [Fact]
    public async Task A_version_whose_slot_is_still_active_is_refused_also_when_its_publication_is_retired()
    {
        await PublishAsync("invoice", "1.0.0", Child);
        await RetireAsync("invoice");

        Assert.Contains("is published", await RefusalAsync("1.0.0"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // The caller calls it through a workflow that nothing else uses.
    public async Task A_version_that_a_published_workflow_starts_is_refused_and_the_workflow_is_named(bool indirect)
    {
        await PublishAsync("invoice", "1.0.0", Child);
        var caller = Child;
        if (indirect)
        {
            await PublishAsync("shipping", "1.0.0", caller = Executable("shipping-v1", caller));
            await PublishAsync("shipping", "2.0.0", Executable("shipping-v2"));
        }
        await PublishAsync("orders", "1.0.0", Executable("orders-v1", caller));
        await PublishAsync("invoice", "2.0.0", NewChild);
        Assert.Contains("Workflow 'Name of orders' still uses version 1.0.0", await RefusalAsync("1.0.0"), StringComparison.Ordinal);

        await PublishAsync("orders", "2.0.0", Executable("orders-v2", NewChild));
        // A run of the old caller can still start the old version.
        _runs.Add("orders", new("orders-v1", "orders:1.0.0"));
        Assert.Contains("'Name of orders'", await RefusalAsync("1.0.0"), StringComparison.Ordinal);

        _runs.Clear();
        await CheckAsync("1.0.0");
    }

    /// <summary>Restoring a version gives the new one the same executable, so callers of the old one run the new one's content too.</summary>
    [Fact]
    public async Task A_version_is_free_when_a_published_version_has_the_same_executable()
    {
        await PublishAsync("invoice", "1.0.0", Child);
        await PublishAsync("orders", "1.0.0", Executable("orders-v1", Child));
        await PublishAsync("invoice", "2.0.0", NewChild);
        await PublishAsync("invoice", "3.0.0", Child);
        _runs.Add("invoice", new(Child.Identity.ArtifactId, "invoice:3.0.0"));
        await CheckAsync("1.0.0");

        // A run that another workflow started does not say which of the two versions it belongs to.
        _runs.Add("invoice", new(Child.Identity.ArtifactId, null));
        Assert.Contains("runs that are not finished", await RefusalAsync("1.0.0"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_deleted_when_the_host_cannot_list_unfinished_runs() =>
        await Assert.ThrowsAsync<WorkflowVersionDeletionUnavailableException>(() =>
            new WorkflowVersionDeletionGuard(_slots, _references, _executables, new Definitions(), TimeProvider.System).EnsureCanDeleteAsync(Version("1.0.0")));

    private async Task<string> RefusalAsync(string version)
    {
        var refusal = await Assert.ThrowsAsync<WorkflowVersionInUseException>(() => CheckAsync(version));
        Assert.Equal($"invoice:{version}", refusal.VersionId);
        return refusal.Message;
    }

    private Task CheckAsync(string version) =>
        new WorkflowVersionDeletionGuard(_slots, _references, _executables, new Definitions(), TimeProvider.System, _runs).EnsureCanDeleteAsync(Version(version));

    private static WorkflowDefinitionVersion Version(string version) => new("invoice", version) { Id = $"invoice:{version}" };

    private async Task PublishAsync(string definitionId, string version, WorkflowExecutable executable)
    {
        await _executables.SaveAsync(executable);
        await RetireAsync(definitionId);
        var activationId = $"{definitionId}:{version}:activation";
        var revision = (await _slots.FindAsync(definitionId, "default"))?.Revision ?? 0;
        Assert.True((await _slots.TryActivateAsync(new(definitionId, "default", activationId, WorkflowActivationSource.Publishing, revision, Now))).Succeeded);
        await _references.SaveAsync(new(activationId, executable.Identity.ArtifactId, "WorkflowDefinition", definitionId, version, definitionId,
            $"{definitionId}:{version}", version, Now, Now, WorkflowExecutableReferenceScope.Published, ActivationId: activationId));
    }

    private async Task UnpublishAsync(string definitionId)
    {
        var slot = await _slots.FindAsync(definitionId, "default");
        Assert.True((await _slots.TryDeactivateAsync(definitionId, "default", WorkflowActivationSource.Publishing, slot!.Revision, Now)).Succeeded);
        await RetireAsync(definitionId);
    }

    private async Task RetireAsync(string definitionId)
    {
        if (await _slots.FindAsync(definitionId, "default") is { } slot)
            await _references.RetireAsync((slot.ActiveActivationId ?? slot.UnpublishedActivationId)!, Now);
    }

    private static WorkflowExecutable Executable(string artifactId, params WorkflowExecutable[] children) => WorkflowArtifactExportFixture.Build(
        new(artifactId, "definition", "version", "1.0.0", $"hash-{artifactId}"), WorkflowArtifactExportFixture.Node("root"),
        new(WorkflowExecutableInputContract.CurrentVersion, []), [.. children.Select(child => WorkflowArtifactExportFixture.DependencyOn(child, "root"))]);

    private sealed class Runs : IUnfinishedWorkflowRunReader
    {
        private readonly List<(string DefinitionId, UnfinishedWorkflowRun Run)> _runs = [];

        public void Add(string definitionId, UnfinishedWorkflowRun run) => _runs.Add((definitionId, run));
        public void Clear() => _runs.Clear();

        public IAsyncEnumerable<UnfinishedWorkflowRun> ListAsync(string definitionId, CancellationToken cancellationToken = default) =>
            _runs.Where(entry => entry.DefinitionId == definitionId).Select(entry => entry.Run).ToAsyncEnumerable();
    }

    private sealed class Definitions : IWorkflowDefinitionStore
    {
        public Task<WorkflowDefinition?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult<WorkflowDefinition?>(new() { Id = id, Name = $"Name of {id}" });

        public Task<WorkflowDefinition> GetAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowDefinition>> ListAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
