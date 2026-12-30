using System.Reflection;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public class ObservedCommit : DispatchProxy
{
    public IWorkerStore Store = null!;
    public Func<CommitBatch, CancellationToken, ValueTask<Committed>> Write = null!;
    public Func<int, long, TimeSpan, int, CancellationToken, ValueTask<Polled>>? Poll;
    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method!.Name == nameof(IWorkerStore.CommitAsync)
            ? Write((CommitBatch)args![0]!, (CancellationToken)args[1]!)
            : method.Name == nameof(IWorkerStore.PollAsync) && Poll is { } poll && args is
                [int partition, long epoch, TimeSpan horizon, int limit, CancellationToken token]
                ? poll(partition, epoch, horizon, limit, token)
                : method.Invoke(Store, args);
}
