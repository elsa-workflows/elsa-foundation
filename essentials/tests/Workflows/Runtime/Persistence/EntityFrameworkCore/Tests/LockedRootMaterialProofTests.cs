using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed class LockedRootMaterialProofTests
{
    [Fact]
    public void A_validated_stamp_matches_only_the_same_scope_root_row_incarnation_and_schema_version()
    {
        var proof = new EfWorkflowExecutableStore.LockedRootMaterialProof();
        var root = new WorkflowExecutableIdentity("artifact", "definition", "definition-version", "1", "sha256:root");
        var stamp = new EfWorkflowExecutableStore.LockedRootMaterialProof.Stamp("tenant", root, "row", "incarnation-1", "1.0.0");
        Assert.False(proof.Matches(stamp));

        proof.Remember(stamp);
        Assert.True(proof.Matches(stamp with { Root = root with { } }));
        // A deleted and saved again root has a new incarnation; another schema version or scope names other bytes.
        Assert.False(proof.Matches(stamp with { Incarnation = "incarnation-2" }));
        Assert.False(proof.Matches(stamp with { SchemaVersion = "2.0.0" }));
        Assert.False(proof.Matches(stamp with { Scope = "other" }));
        Assert.False(proof.Matches(stamp with { Root = root with { ArtifactHash = "sha256:other" } }));
    }
}
