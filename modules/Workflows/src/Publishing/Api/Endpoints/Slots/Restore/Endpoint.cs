using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Api.Requests;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using MinimalEndpoints;

namespace Elsa.Workflows.Publishing.Api.Endpoints.Slots.Restore;

[Post("/publishing/workflows/{definitionId}/slots/{slotName}/restore")]
[RequirePermission(WorkflowPublishingPermissions.Manage)]
internal sealed class Endpoint(
    IPublicationSlotRestorer restorer,
    IPublicationRecordStore publicationStore) : ApiEndpoint<RestorePublicationSlotRequest, PublicationSlotView>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "RestorePublicationSlotEndpoint";
        options.Accepts = ["application/json"];
        // The published operation reads nothing from the request body.
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task<PublicationSlotView> HandleAsync(RestorePublicationSlotRequest request, CancellationToken cancellationToken)
    {
        WorkflowActivationSlot slot;
        try
        {
            slot = await restorer.RestoreAsync(request.DefinitionId, request.SlotName, cancellationToken);
        }
        catch (PublicationSlotNotFoundException exception)
        {
            throw new EntityNotFoundException(exception.Message);
        }

        return await PublicationSlotViews.ComposeAsync(slot, publicationStore, cancellationToken);
    }
}
