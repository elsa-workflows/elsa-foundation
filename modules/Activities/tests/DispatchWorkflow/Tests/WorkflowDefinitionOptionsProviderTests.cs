using Elsa.Activities.DispatchWorkflow.Design.Services;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Filters;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Activities.DispatchWorkflow.Tests;

public sealed class WorkflowDefinitionOptionsProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Options_are_the_visible_definitions_with_one_live_published_artifact()
    {
        var references = new InMemoryWorkflowExecutableSourceReferenceStore();
        await references.SaveAsync(Source("visible-ref", "visible"));
        await references.SaveAsync(Source("ambiguous-a", "ambiguous"));
        await references.SaveAsync(Source("ambiguous-b", "ambiguous"));
        await references.SaveAsync(Source("test-ref", "test-run", WorkflowExecutableReferenceScope.TestRun));
        await references.SaveAsync(Source("retired-ref", "retired") with { DeletedAt = Now.AddMinutes(-1) });
        var definitions = new DefinitionStore("visible", "missing", "ambiguous", "test-run", "retired");
        var provider = new WorkflowDefinitionOptionsProvider(definitions, references, new FakeTimeProvider(Now));

        var option = Assert.Single(await provider.GetOptionsAsync(null!));

        Assert.Equal(("Name of visible", "visible"), (option.Label, option.Value.GetString()));
        Assert.Equal(DispatchWorkflowConstants.WorkflowDefinitionOptionsKey, provider.Key);
    }

    private static WorkflowExecutableSourceReference Source(string id, string definition,
        WorkflowExecutableReferenceScope scope = WorkflowExecutableReferenceScope.Published) =>
        new(id, id + "-artifact", "WorkflowDefinitionVersion", definition + "-version", "1.0.0", definition, definition + "-version", "1.0.0",
            Now, scope == WorkflowExecutableReferenceScope.Published ? Now : null, scope);

    private sealed class DefinitionStore(params string[] ids) : IWorkflowDefinitionStore
    {
        private readonly WorkflowDefinition[] _definitions = [.. ids.Select(id => new WorkflowDefinition { Id = id, Name = "Name of " + id })];

        public Task<WorkflowDefinition> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_definitions.Single(definition => definition.Id == id));

        public Task<WorkflowDefinition?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_definitions.SingleOrDefault(definition => definition.Id == id));

        public Task<IReadOnlyList<WorkflowDefinition>> ListAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WorkflowDefinition>>(_definitions);
    }
}
