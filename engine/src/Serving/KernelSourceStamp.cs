using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Serving;

internal static class KernelSourceStamp
{
    // Every start hashes its source, and its commit hashes the stored source again.
    private static readonly JsonHashContract<WorkflowExecutableSourceReference> SourceHash =
        JsonHashInput.CreateContract<WorkflowExecutableSourceReference>();

    internal static WorkflowPublishedStart Published(WorkflowExecutableSourceReference source, KernelServedSlot served, string? subjectId) =>
        new(source.SourceReferenceId, source.SourceKind, source.SourceId, source.SourceVersion, source.DefinitionVersionId, source.ArtifactVersion,
            served.ActivationId, served.SlotId, served.SlotName, served.Revision, Digest(source), subjectId);

    internal static string Digest(WorkflowExecutableSourceReference source) => SourceHash.Hash(source);
}
