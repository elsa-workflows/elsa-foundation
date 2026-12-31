using Elsa.Api.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Api.Requests;
using Elsa.Workflows.Publishing.Api.Services;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using MinimalEndpoints;

namespace Elsa.Workflows.Publishing.Api.Endpoints.Workflows.Preflight;

[Post("/publishing/workflows/{versionId:regex(^(?!drafts$).+$)}/preflight")]
[RequirePermission(WorkflowPublishingPermissions.Read)]
internal sealed class Endpoint(
    PublicationSnapshotReviewService reviews,
    IWorkflowDefinitionVersionStore versionStore,
    IWorkflowDefinitionVersionLayoutStore layoutStore,
    TimeProvider timeProvider,
    IWorkflowExecutableCompiler compiler,
    WorkflowPublicationPreflightReader preflightReader,
    NormalizedPrincipalValidator principalValidator) : ApiEndpoint<PreflightWorkflowPublication, PublicationPreflightView>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "PreflightWorkflowPublicationEndpoint";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
        options.Convention(builder => builder.WithMetadata(
            new WorkflowPublicationProblemEndpointMetadata(expressionValidation: false)));
    }

    public override async Task<PublicationPreflightView> HandleAsync(PreflightWorkflowPublication request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var tenantId = PublicationRequestTenant.Resolve(HttpContext.User, principalValidator);
        var executable = await compiler.CompileAsync(
            new WorkflowExecutableCompileRequest(
                request.VersionId,
                WorkflowExecutableReferenceScope.Published,
                now,
                now,
                ExpiresAt: null,
                "artifact-",
                new Dictionary<string, string> { ["slice"] = "workflow-execution-vertical-slice" },
                TenantId: tenantId),
            cancellationToken);
        var plan = await preflightReader.EvaluateAsync(
            executable,
            PublicationIntents.RequestIntent(request.Action, request.SlotName),
            request.ExpectedPublicationId,
            $"preflight:{request.VersionId}",
            cancellationToken);
        var version = await versionStore.GetWithDefinitionAsync(request.VersionId, cancellationToken);
        var layout = await layoutStore.FindByVersionIdAsync(request.VersionId, cancellationToken);
        var issued = await reviews.IssueAsync(
            reviews.ComputeCandidateHash(version.State, layout?.Records ?? []),
            plan,
            request.Action is { } action ? PublicationIntentContract.ToModel(action) : null,
            request.SlotName,
            request.ExpectedPublicationId,
            tenantId,
            cancellationToken);
        return PublicationPreflightView.From(issued, plan, request.VersionId);
    }
}
