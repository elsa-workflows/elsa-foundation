using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Tasks.Core;
using Elsa.Workflows;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

/// <summary>
/// Makes the app's workflow classes the versions that run, when the app starts. An unchanged workflow compiles to the same artifact,
/// so nothing is written for it. When instances run different versions of the app, the last one started decides which version new runs use.
/// </summary>
internal sealed class PublishWorkflows(
    EmbeddedWorkflows workflows,
    IServiceProvider services,
    InstalledActivities activities,
    IWellKnownTypeRegistry types,
    IWorkflowExecutableCompiler compiler,
    IWorkflowExecutableStore executables,
    IWorkflowActivationAuthority activations,
    IWorkflowActivationCoordinator coordinator,
    TimeProvider time) : IStartupTask
{
    private const string Version = "1.0.0";
    private const int MaxAttempts = 10;
    private static readonly WorkflowActivationSource Source = new("code");

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        foreach (var type in workflows.WorkflowTypes)
            await PublishAsync(type, cancellationToken);
    }

    private async Task PublishAsync(Type type, CancellationToken cancellationToken)
    {
        WorkflowExecutable executable;
        try
        {
            executable = await CompileAsync(type, cancellationToken);
        }
        catch (WorkflowExecutableCompilationException exception)
        {
            throw new InvalidOperationException($"Workflow '{type}' could not be published: {Reason(exception)}", exception);
        }

        await executables.SaveAsync(executable, cancellationToken);
        for (var attempt = 1; ; attempt++)
        {
            var result = await ActivateAsync(executable, cancellationToken);
            if (result.Succeeded)
                return;
            // Another instance of the app published at the same moment. Look again: usually it published this same version.
            if (result.Conflict != WorkflowActivationConflict.RevisionMismatch || attempt == MaxAttempts)
                throw new InvalidOperationException($"Workflow '{type}' could not be published: {result.Diagnostic}");
        }
    }

    private static string Reason(WorkflowExecutableCompilationException exception) => exception.InnerException switch
    {
        ActivityDataSelectionRejectedException refused => string.Join(" ", refused.Findings.Select(finding => $"{finding.Path}: {finding.Message}")),
        { } cause => cause.Message,
        null => exception.Message
    };

    private async Task<WorkflowExecutable> CompileAsync(Type type, CancellationToken cancellationToken)
    {
        var id = EmbeddedWorkflows.DefinitionId(type);
        var workflow = (ICodeFirstWorkflow)ActivatorUtilities.CreateInstance(services, type);
        RegisterTypes(workflow.RequestType);
        var sequence = (await activities.ListByDefinitionAsync(ActivityCatalogStableIds.DefinitionId("Elsa.Sequence")!, cancellationToken)).Single();
        var now = time.GetUtcNow();
        return await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: id,
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-")
        {
            Source = new WorkflowExecutableCompileSource(id, id, Version, workflow.Compile(sequence.Id), Source.Kind, id, Version)
        }, cancellationToken);
    }

    /// <summary>A start checks each request value against its declared type, so the app must know the types that no activity uses.</summary>
    private void RegisterTypes(Type requestType)
    {
        foreach (var type in WorkflowRequestInputs.ValueTypes(requestType))
        {
            var alias = TypeAliasConvention.CanonicalAlias(type);
            if (!types.TryGetType(alias, out _))
                types.RegisterType(type, alias);
        }
    }

    private async Task<WorkflowActivationResult> ActivateAsync(WorkflowExecutable executable, CancellationToken cancellationToken)
    {
        var id = executable.Identity.DefinitionId;
        var slot = await activations.FindAsync(id, EmbeddedWorkflows.SlotName, cancellationToken);
        var activationId = Guid.NewGuid().ToString("N");
        var now = time.GetUtcNow();
        var reference = new WorkflowExecutableSourceReference(
            WorkflowActivationReferenceIdentity.Create(activationId), executable.Identity.ArtifactId, Source.Kind, id, Version,
            id, id, Version, now, now, WorkflowExecutableReferenceScope.Published);
        return await coordinator.ActivateAsync(
            new(executable, reference, EmbeddedWorkflows.SlotName, activationId, Source, slot?.Revision ?? 0), cancellationToken);
    }
}
