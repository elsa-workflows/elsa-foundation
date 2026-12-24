extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Http.Kernel;
using Elsa.Activities.Http.Models;
using Elsa.Serialization.Core;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Http.Activities;

public sealed partial class WriteHttpResponse : Contracts.IActivity
{
    ValueTask<Contracts.ActivityTransition> Contracts.IActivity.ExecuteAsync(Contracts.ActivityExecutionContext context)
    {
        try
        {
            var headers = Headers ?? new Dictionary<string, string[]>();
            HttpFields.CheckResponseHeaders(headers);
            var result = new HttpResponseInstruction(StatusCode > 0 ? StatusCode : 200, headers, Body, ContentType);
            var item = JsonSerializer.SerializeToElement(result, JsonBaseline.Options);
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
