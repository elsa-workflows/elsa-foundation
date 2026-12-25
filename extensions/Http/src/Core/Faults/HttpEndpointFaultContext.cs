using Microsoft.AspNetCore.Http;

namespace Elsa.Http.Core.Faults;

/// <summary>A request to a workflow HTTP endpoint that could not be answered.</summary>
public record HttpEndpointFaultContext(HttpContext HttpContext, Exception Exception, CancellationToken CancellationToken);
