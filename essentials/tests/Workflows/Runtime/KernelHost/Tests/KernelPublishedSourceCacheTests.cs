using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelPublishedSourceCacheTests
{
    [Fact]
    public void A_remembered_source_answers_only_for_its_key_and_the_served_snapshot_it_was_resolved_against()
    {
        var serving = new KernelServing();
        var cache = new KernelPublishedSourceCache();
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("candidate", "artifact", "definition", "definition", "1",
            "definition", "definition-version", "1", now, now, WorkflowExecutableReferenceScope.Published);
        var selection = new WorkflowExecutableSourceSelection(slotId: "slot");

        cache.Remember("default", "artifact", null, source, serving.Snapshot);
        Assert.Same(source, cache.Find("default", "artifact", null, serving));
        Assert.Null(cache.Find("default", "artifact", selection, serving));
        Assert.Null(cache.Find("other", "artifact", null, serving));

        // An entry resolved against an earlier snapshot is not served, and a refused target is forgotten.
        cache.Remember("default", "artifact", selection, source, new object());
        Assert.Null(cache.Find("default", "artifact", selection, serving));
        cache.Forget("default", "artifact", null);
        Assert.Null(cache.Find("default", "artifact", null, serving));
    }
}
