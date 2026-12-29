using Elsa.Http.Core.Routing;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Elsa.Workflows.Runtime.Http.Routes;

/// <summary>Uses the route manifest's equivalence rule without changing persisted endpoint stimulus hashes.</summary>
internal sealed class HttpIngressReservationPolicy : IIngressReservationPolicy
{
    public string StimulusType => HttpEndpointRouting.StimulusType;

    public bool Conflicts(RuntimeIngressReservationDescriptor first, RuntimeIngressReservationDescriptor second) => Read(first) == Read(second);

    private static TriggerOperationException Unavailable(string message, Exception? cause = null) =>
        new("unavailable", message, innerException: cause ?? new InvalidDataException(message));

    private static (string Route, string Method) Read(RuntimeIngressReservationDescriptor claim)
    {
        if (claim.StimulusType != HttpEndpointRouting.StimulusType ||
            !claim.Metadata.TryGetValue(HttpEndpointRouting.TemplateMetadataKey, out var route) ||
            !claim.Metadata.TryGetValue(HttpEndpointRouting.MethodMetadataKey, out var method))
            throw Unavailable("An HTTP reservation has no route and method.");
        var path = "/" + route; // The template of the root is empty.
        try { _ = RoutePatternFactory.Parse(path); }
        catch (RoutePatternException exception) { throw Unavailable("An HTTP reservation has invalid route syntax.", exception); }
        if (method.Length == 0 || method.Any(character => !char.IsAsciiLetterOrDigit(character) && !"!#$%&'*+-.^_`|~".Contains(character)))
            throw Unavailable("An HTTP reservation has invalid method metadata.");
        // {*rest} and {**rest} match the same requests; they differ only in the links that ASP.NET Core makes from them.
        return (RouteTemplateIdentity.Canonicalize(path).Replace("{**", "{*", StringComparison.Ordinal), method.ToUpperInvariant());
    }
}
