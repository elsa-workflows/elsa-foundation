
namespace Elsa.Http.Core.Faults;

/// <summary>Writes the response for a request to a workflow HTTP endpoint that timed out or faulted.</summary>
public interface IHttpEndpointFaultHandler
{
    ValueTask HandleAsync(HttpEndpointFaultContext context);
}
