using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Activities.Http.StandaloneTriggers;

internal sealed class HttpStandaloneResponseReader(IRuntimeStandaloneResponseReader reader, HttpPreparedRequestTransport transport)
    : IRuntimeStandaloneHttpResponseReader
{
    public async ValueTask<RuntimeStandaloneHttpResponse> ReadAsync(TriggerScope scope, string sourceOutboxItemId,
        CancellationToken cancellationToken)
    {
        var response = await reader.ReadAsync(scope, sourceOutboxItemId, cancellationToken);
        return response.State switch
        {
            RuntimeStandaloneResponseState.Pending => new(RuntimeStandaloneHttpResponseState.Pending),
            RuntimeStandaloneResponseState.Missing => new(RuntimeStandaloneHttpResponseState.Missing),
            RuntimeStandaloneResponseState.TooLarge => new(RuntimeStandaloneHttpResponseState.TooLarge),
            RuntimeStandaloneResponseState.Refused => new(RuntimeStandaloneHttpResponseState.Refused),
            RuntimeStandaloneResponseState.Ready when response is { ActorReference: { } actor, Payload: { } payload }
                => transport.ReadResponse(actor, payload),
            _ => throw new InvalidDataException("The retained workflow response is invalid.")
        };
    }
}
