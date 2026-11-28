using System.Collections.Concurrent;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class PublishedExecutablePinBatcherTests
{
    private static readonly WorkflowExecutableIdentity Executable = new("artifact", "definition", "version", "1", "hash");
    private static readonly KernelExecutableSelection Selection = new("artifact", "definition", Executable, null, null);

    [Fact]
    public async Task Starts_immediately_and_coalesces_only_waiters_for_the_same_selection()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancelled = new CancellationTokenSource();
        var batcher = new PublishedExecutablePinBatcher();
        var firstCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batchCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new ConcurrentQueue<string[]>();
        var first = batcher.ProtectAsync(Selection, Pin("first"), Write, deadline.Token).AsTask();
        Assert.Equal(["first"], Assert.Single(writes));

        var second = batcher.ProtectAsync(Selection, Pin("second"), Write, cancelled.Token).AsTask();
        var third = batcher.ProtectAsync(Selection, Pin("third"), Write, deadline.Token).AsTask();
        var different = batcher.ProtectAsync(Selection with { Definition = "other" }, Pin("other"), Write, deadline.Token);
        Assert.True(await different);
        firstCommit.SetResult();
        await batchEntered.Task.WaitAsync(deadline.Token);
        Assert.False(third.IsCompleted);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        batchCommit.SetResult();
        Assert.True(await first);
        Assert.True(await third);
        Assert.Collection(writes, actors => Assert.Equal(["first"], actors), actors => Assert.Equal(["other"], actors),
            actors => Assert.Equal(["second", "third"], actors));

        async ValueTask<bool> Write(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, CancellationToken token, KernelExecutableSelection _)
        {
            var actors = pins.Select(pin => pin.ActorReference).ToArray();
            writes.Enqueue(actors);
            if (actors is ["first"]) await firstCommit.Task.WaitAsync(deadline.Token);
            if (actors is ["second", "third"])
            {
                Assert.False(token.CanBeCanceled);
                batchEntered.SetResult();
                await batchCommit.Task.WaitAsync(deadline.Token);
            }
            return true;
        }
    }

    [Fact]
    public async Task An_atomic_refusal_checks_each_start_independently()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var batcher = new PublishedExecutablePinBatcher();
        var firstCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = batcher.ProtectAsync(Selection, Pin("first"), Write, deadline.Token).AsTask();
        var released = batcher.ProtectAsync(Selection, Pin("released"), Write, deadline.Token).AsTask();
        var valid = batcher.ProtectAsync(Selection, Pin("valid"), Write, deadline.Token).AsTask();
        firstCommit.SetResult();
        Assert.True(await first);
        Assert.False(await released);
        Assert.True(await valid);

        async ValueTask<bool> Write(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, CancellationToken token, KernelExecutableSelection _)
        {
            if (pins.Count > 1) return false;
            var actor = pins.Single().ActorReference;
            if (actor == "first") await firstCommit.Task.WaitAsync(token);
            return actor != "released";
        }
    }

    private static RuntimeKernelExecutablePin Pin(string actor) => new(new("tenant"), "tenant", actor, Executable, "issuance");
}
