using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Native;
using Xunit;

using static Elsa.Workflows.Runtime.KernelHost.TestSupport.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelPublishedSourceCacheTests
{
    [Fact]
    public async Task A_remembered_source_answers_only_for_its_key_and_the_served_snapshot_it_was_resolved_against()
    {
        var serving = new KernelServing { ProtectsRequestStarts = true };
        var cache = new KernelPublishedSourceCache();
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("candidate", "artifact", "definition", "definition", "1",
            "definition", "definition-version", "1", now, now, WorkflowExecutableReferenceScope.Published);
        var selection = new WorkflowExecutableSourceSelection(slotId: "slot");

        cache.Remember("default", "artifact", null, source, serving.Generation);
        Assert.Same(source, cache.Find("default", "artifact", null, serving));
        Assert.Null(cache.Find("default", "artifact", selection, serving));
        Assert.Null(cache.Find("other", "artifact", null, serving));

        // A refused target is forgotten.
        cache.Remember("default", "artifact", selection, source, serving.Generation);
        Assert.Same(source, cache.Find("default", "artifact", selection, serving));
        cache.Forget("default", "artifact", selection);
        Assert.Null(cache.Find("default", "artifact", selection, serving));

        // Serving another workflow replaces the served slots, and every entry resolved before it starts again.
        var before = serving.Generation;
        await serving.ServeHostWorkflowAsync(MapShipped(
            Compiled.ExecutableOf("local@1", "local", Compiled.Sequence("root",
                Compiled.WriteLine("line", Compiled.Literal("text", "local"))))));
        Assert.NotEqual(before, serving.Generation);
        Assert.Null(cache.Find("default", "artifact", null, serving));
    }
}
