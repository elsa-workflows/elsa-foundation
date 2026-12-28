using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Responding;
using Elsa.Http.Core.Routing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Http.TestRuns;

internal sealed partial class HttpTestRunDriver : ITestRunRequestDriver<EventReply>
{
    public bool HoldsReply(IReadOnlyDictionary<string, string> metadata) =>
        metadata.GetValueOrDefault(HttpEndpointRouting.ResponseModeMetadataKey) == nameof(ResponseMode.Sync);

    public WorkflowTestRunHeldReply CaptureReply(EventReply reply, bool ownerAccepted) =>
        HttpWorkflowResponse.CaptureTestRunReply(HttpWorkflowResponse.Present(reply), ownerAccepted);
}
