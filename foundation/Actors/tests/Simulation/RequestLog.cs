namespace Elsa.Actors.Simulation;

/// <summary>Observes the registrations used by a simulated ingress and its reply transport.</summary>
public sealed class RequestLog(string node, SimulationFlaw flaws = SimulationFlaw.None)
{
    internal Requests Requests { get; } = new(node, (Flaw)flaws);

    public static RequestLog From(HeldRootRequests edge) => new(edge.Pending);
    private RequestLog(Requests pending) : this() => Requests = pending;

    public HeldOperatorRequests Operators => new(Requests);
    public PendingRequest OpenBound(string id, long deadline, string tenant, object? ambient) =>
        new(Requests.OpenBound(id, deadline, tenant, ambient));
    public Task<Reply> CompletionOf(PendingRequest request) => Requests.CompletionOf(request.Request);
    public bool TryReceive(Reply reply, long? receivedAt) => Requests.TryReceive(reply, receivedAt);

    public RequestLog() : this(Guid.NewGuid().ToString("N")) { }

    public void Timeout(PendingRequest request) => Requests.Timeout(request.Request);
    public void Disconnect(PendingRequest request) => Requests.Disconnect(request.Request);
    public long RejectedTenantReplies => Requests.RejectedTenantReplies;
    public IReadOnlyCollection<PendingRequest> All => Requests.All.Select(request => new PendingRequest(request)).ToArray();
    public PendingRequest Open(string id, long deadline) => new(Requests.Open(id, deadline));
    public bool IsOpen(PendingRequest request) => Requests.IsOpen(request.Request);
    public void Receive(Reply reply) => Requests.Receive(reply);
    public bool TryReceive(Reply reply) => Requests.TryReceive(reply);
    public void Expire(long now) => Requests.Expire(now);
}

public sealed class PendingRequest
{
    internal PendingRequest(Request request) => Request = request;
    internal Request Request { get; }
    public const string Response = Durable.Request.Response;
    public InstanceStatus? Status => Request.Status;
    public string ReplyAddress(string node, bool beforeCommit = false) => Request.ReplyAddress(node, beforeCommit);
    public HeldRootRequest Hold(string tenant, string node, bool early, TimeSpan? keepFor) =>
        new(tenant, node, Request, early, keepFor);
    public string Id => Request.Id;
    public bool Done => Request.Done;
    public string Registration => Request.Registration;
    public string? Tenant => Request.Tenant;
    public long Deadline => Request.Deadline;
    public Reply? AcceptedResponse => Request.AcceptedResponse;
    public int Ends => Request.Ends;
    public int Responses => Request.Responses;
    public string? Error => Request.Error;
    public object? Answer => Request.Answer;
}
