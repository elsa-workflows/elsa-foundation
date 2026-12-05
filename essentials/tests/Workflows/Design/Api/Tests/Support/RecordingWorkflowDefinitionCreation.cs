using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Filters;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Stores;

namespace Elsa.Workflows.Design.Api.Tests.Support;

internal sealed class RecordingWorkflowDefinitionCreation : IAddWorkflowDefinitionCommand, IWorkflowDefinitionStore
{
    public WorkflowDefinition? Definition { get; private set; }
    public WorkflowDefinitionDraft? Draft { get; private set; }
    public IReadOnlyCollection<DesignMetadataRecord>? Layout { get; private set; }
    public DesignOperationKey? OperationKey { get; private set; }

    public Task<WorkflowDefinitionCreated> Execute(
        DesignOperationKey operationKey,
        WorkflowDefinition workflowDefinition,
        WorkflowDefinitionDraft draft,
        CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The API must use the layout-aware creation operation.");

    public Task<WorkflowDefinitionCreated> Execute(
        DesignOperationKey operationKey,
        WorkflowDefinition workflowDefinition,
        WorkflowDefinitionDraft draft,
        IReadOnlyCollection<DesignMetadataRecord> layout,
        CancellationToken cancellationToken)
    {
        OperationKey = operationKey;
        Definition = workflowDefinition;
        Draft = draft;
        Layout = layout;
        return Task.FromResult(new WorkflowDefinitionCreated(workflowDefinition.Id, draft.Id));
    }

    public Task<WorkflowDefinition> GetAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Definition is { } definition && definition.Id == id
            ? definition
            : throw new InvalidOperationException($"Definition '{id}' was not created."));

    public Task<WorkflowDefinition?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<WorkflowDefinition>> ListAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
