extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Http.Kernel;
using Elsa.Activities.Http.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Http.Activities;

public sealed partial class WriteHttpResponse : Contracts.IActivity
{
    ValueTask<Contracts.ActivityTransition> Contracts.IActivity.ExecuteAsync(Contracts.ActivityExecutionContext context)
    {
        try
        {
            var authored = Headers is null ? null : JsonSerializer.SerializeToNode(Headers)!.AsObject();
            var normalized = HttpFields.AuthoredResponseHeaders(authored);
            var result = new HttpResponseInstruction(StatusCode > 0 ? StatusCode : 200,
                (Headers?.Keys ?? []).Where(normalized.ContainsKey).ToDictionary(key => key, key => new[] { normalized[key] }),
                Body, ContentType);
            var item = JsonSerializer.SerializeToElement(result, HttpWorkflowRequest.WireOptions);
            return ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete, item)
                .With(Contracts.Effect.Reply(item)));
        }
        catch (HttpFieldsException refused)
        {
            return ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Fault,
                Fault: new Contracts.ActivityFault("http.headers.invalid", refused.Message)));
        }
    }
}
