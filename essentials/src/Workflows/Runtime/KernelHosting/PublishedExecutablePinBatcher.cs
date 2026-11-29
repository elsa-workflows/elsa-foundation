using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Combines starts queued while an exact publication already has a pin write in flight.</summary>
internal sealed class PublishedExecutablePinBatcher
{
    private const int BatchSize = 16;
    private const int MaximumPendingPerPublication = 4 * BatchSize;
    private readonly object _gate = new();
    private readonly Dictionary<KernelExecutableSelection, Queue<Request>> _pending = new();

    internal delegate ValueTask<bool> WritePins(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, CancellationToken token,
        KernelExecutableSelection selection);

    private sealed record Request(RuntimeKernelExecutablePin Pin, CancellationToken Token)
    {
        internal TaskCompletionSource<bool> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal ValueTask<bool> ProtectAsync(KernelExecutableSelection selection, RuntimeKernelExecutablePin pin,
        WritePins write, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = new Request(pin, token);
        var start = false;
        var queued = false;
        lock (_gate)
        {
            if (!_pending.TryGetValue(selection, out var queue))
            {
                _pending.Add(selection, queue = new());
                start = true;
            }
            if (queue.Count < MaximumPendingPerPublication)
            {
                queue.Enqueue(request);
                queued = true;
            }
        }
        if (!queued) return write([pin], token, selection);
        if (start) _ = DrainAsync(selection, write);
        return new(request.Result.Task.WaitAsync(token));
    }

    private async Task DrainAsync(KernelExecutableSelection selection, WritePins write)
    {
        while (true)
        {
            List<Request> batch = [];
            lock (_gate)
            {
                var queue = _pending[selection];
                if (queue.Count == 0)
                {
                    _pending.Remove(selection);
                    return;
                }
                while (batch.Count < BatchSize && queue.TryDequeue(out var next))
                {
                    if (next.Token.IsCancellationRequested) next.Result.TrySetCanceled(next.Token);
                    else batch.Add(next);
                }
            }
            if (batch.Count == 0) continue;
            if (batch.Count == 1)
            {
                await WriteOneAsync(batch[0], selection, write);
                continue;
            }

            try
            {
                // A single caller may leave while its neighbours still need their pins. The writer
                // bounds the shared operation. A pin for a disarmed preparation is cleaned up by proof.
                var pins = batch.Select(request => request.Pin).Distinct().ToArray();
                if (await write(pins, CancellationToken.None, selection))
                {
                    foreach (var request in batch) Complete(request, true);
                    continue;
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException)
            {
                // Resolve a bad or conflicting individual pin without rejecting its neighbours.
            }
            catch (Exception error)
            {
                foreach (var request in batch) Complete(request, false, error);
                continue;
            }

            // A released pin can refuse an atomic batch. Apply the existing single-pin rules
            // to each start before telling any of them whether it can proceed.
            foreach (var request in batch) await WriteOneAsync(request, selection, write);
        }
    }

    private static async Task WriteOneAsync(Request request, KernelExecutableSelection selection, WritePins write)
    {
        try { Complete(request, await write([request.Pin], request.Token, selection)); }
        catch (Exception error) { Complete(request, false, error); }
    }

    private static void Complete(Request request, bool result, Exception? error = null)
    {
        if (request.Token.IsCancellationRequested) request.Result.TrySetCanceled(request.Token);
        else if (error is not null) request.Result.TrySetException(error);
        else request.Result.TrySetResult(result);
    }
}
