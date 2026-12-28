namespace Elsa.Workflows.Engine.Model;

internal static class PrototypeHttp
{
    public static Node HttpEndpoint(string id, Binding path, string method = "POST", bool respondBeforeCommit = false, Binding? routeValues = null)
    {
        var node = TestWf.Node<HttpEndpoint>(id, ("Path", path), ("Method", method), ("RespondBeforeCommit", respondBeforeCommit));
        if (routeValues is not null) node.Inputs["RouteValues"] = routeValues;
        return node;
    }

    public static Node Respond(string id, Binding body, int status = 200, string contentType = "text/plain", Binding? headers = null) =>
        headers is null
            ? TestWf.Node<WriteHttpResponse>(id, ("StatusCode", status), ("ContentType", contentType), ("Body", body))
            : TestWf.Node<WriteHttpResponse>(id, ("StatusCode", status), ("ContentType", contentType), ("Body", body), ("Headers", headers));

    /// <summary>
    /// The HTTP endpoints a run of <paramref name="workflow"/> can begin at: where a run begins, and allowed to start one. Every
    /// other HttpEndpoint of the workflow is a wait.
    /// </summary>
    public static IEnumerable<Node> StartEndpoints(Workflow workflow) =>
        NativeStartTriggers.StartsOf(workflow.Root).Where(node => node.Runs<HttpEndpoint>() && StartOption.CanStart(node));
}
