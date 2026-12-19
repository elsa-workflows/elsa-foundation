namespace Kernel.Native;

public static class PrototypeHttp
{
    public static Node HttpEndpoint(string id, Binding path, string method = "POST", bool respondBeforeCommit = false, Binding? routeValues = null)
    {
        var node = Wf.Node<HttpEndpoint>(id, ("Path", path), ("Method", method), ("RespondBeforeCommit", respondBeforeCommit));
        if (routeValues is not null) node.Inputs["RouteValues"] = routeValues;
        return node;
    }

    public static Node Respond(string id, Binding body, int status = 200, string contentType = "text/plain", Binding? headers = null) =>
        headers is null
            ? Wf.Node<WriteHttpResponse>(id, ("StatusCode", status), ("ContentType", contentType), ("Body", body))
            : Wf.Node<WriteHttpResponse>(id, ("StatusCode", status), ("ContentType", contentType), ("Body", body), ("Headers", headers));

    /// <summary>
    /// The HTTP endpoints a run of <paramref name="workflow"/> can begin at: where a run begins, and allowed to start one. Every
    /// other HttpEndpoint of the workflow is a wait.
    /// </summary>
    public static IEnumerable<Node> StartEndpoints(Workflow workflow) =>
        NativeStartTriggers.StartsOf(workflow.Root).Where(node => node.Type == typeof(HttpEndpoint) && NativeStartTriggers.CanStart(node));
}
