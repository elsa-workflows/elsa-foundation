using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Core.Models;

namespace Elsa.Workflows.Publishing.Api.Requests;

internal sealed record GetPublicationRecord(string PublicationId);

internal sealed record GetWorkflowPublicationPolicy(string DefinitionId);

internal sealed record SetWorkflowPublicationPolicy(
    string DefinitionId,
    PublicationPolicyDefaultActionView DefaultAction,
    string DefaultSlotName = "default",
    long ExpectedRevision = 0);

internal sealed record PreflightWorkflowPublication(
    string VersionId,
    PublicationActionView? Action = null,
    string? SlotName = null,
    string? ExpectedPublicationId = null);

internal sealed record PreflightWorkflowPublicationSnapshot(
    string DefinitionId,
    WorkflowDefinitionState State,
    IReadOnlyCollection<DesignMetadataRecord> Layout,
    PublicationActionView? Action = null,
    string? SlotName = null,
    string? ExpectedPublicationId = null);

internal sealed record PublishWorkflowRequest(
    string VersionId,
    PublicationActionView? Action = null,
    string? SlotName = null,
    string? ExpectedPublicationId = null,
    string? PreflightToken = null);

internal sealed record UnpublishPublicationSlotRequest(string DefinitionId, string SlotName);

internal sealed record UnpublishPublicationSlotAtRevisionRequest(string DefinitionId, string SlotName, long ExpectedRevision);

internal sealed record RestorePublicationSlotRequest(string DefinitionId, string SlotName);
