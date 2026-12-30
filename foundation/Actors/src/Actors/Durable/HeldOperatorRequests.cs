using Elsa.Actors.Core;
using Elsa.Actors.Admissions;

namespace Elsa.Actors.Durable;

/// <summary>Opens a tenant-bound wait without exposing the worker's request registry.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class HeldOperatorRequests
{
    private readonly Requests _requests;

    internal HeldOperatorRequests(Requests requests) => _requests = requests;

    public Waiter Open(string id, long deadline, string tenant, string node) =>
        new(_requests, _requests.OpenBound(id, deadline, tenant, null), node);

    public sealed class Waiter
    {
        private readonly Requests _requests;
        private readonly Request _request;
        private readonly Task<Reply> _completion;

        internal Waiter(Requests requests, Request request, string node)
        {
            _requests = requests;
            _request = request;
            _completion = requests.CompletionOf(request);
            Route = new(request.ReplyAddress(node), request.Deadline);
        }

        public HeldReply Route { get; }
        public Task Completion => _completion;
        public void Disconnect() => _requests.Disconnect(_request);
        public void Timeout() => _requests.Timeout(_request);

        public async ValueTask<Core.Reply> ReadAsync(Func<string, string> refusalError)
        {
            var answer = await _completion;
            return answer.Item is CreationResult refusal
                ? new(null, refusal.OwningOperation, Error: refusalError(refusal.Result))
                : new(answer.Channel, answer.Item, (ActorStatus?)answer.Status, answer.Error);
        }
    }
}
