namespace Elsa.Http.Core.Routing;

/// <summary>Where the workflow endpoints are served, so that their routes can be compared with those of the host.</summary>
public sealed class HttpRoutePublicationOptions
{
    public string BasePath { get; set; } = "/workflows/http";
}
