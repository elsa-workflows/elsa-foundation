namespace Elsa.Activities.Http.Receiving;

/// <summary>
/// How an HTTP endpoint delivers the response of the workflow. The mode travels with the trigger binding but is not
/// part of its identity: two endpoints that differ only in their mode share a routing key.
/// </summary>
public enum ResponseMode
{
    /// <summary>
    /// The async/202 compatibility mode: the endpoint replies <c>202 Accepted</c> the moment it
    /// starts (or resumes) the workflow, and a <c>WriteHttpResponse</c> records a durable artifact rather than
    /// writing a live response. Existing persisted endpoint metadata without a response mode continues to use this
    /// behavior; newly published endpoints default to <see cref="Sync"/>.
    /// </summary>
    Async = 0,

    /// <summary>
    /// The synchronous response mode: the middleware holds the request open on the caller's async flow
    /// while the dispatch drains inline, so a <c>WriteHttpResponse</c> the run reaches can write the live
    /// response in the same exchange. Degrades to <c>202 Accepted</c> when the workflow suspends before writing
    /// a response, writes no response, or dispatches non-locally. This is the default for newly published endpoints.
    /// </summary>
    Sync = 1
}
