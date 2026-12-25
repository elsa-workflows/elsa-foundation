using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests.Alterations;

public sealed class AlterationModelTests
{
    [Fact]
    public void ExecutionAuthorityPartitionKey_IsUnambiguousAndIncludesMetadata()
    {
        var first = WorkflowExecutionAuthoritySnapshot.PartitionKey("system\u001froot", "initiator");
        var second = WorkflowExecutionAuthoritySnapshot.PartitionKey("system", "root\u001finitiator");
        var approved = WorkflowExecutionAuthoritySnapshot.PartitionKey(
            "system",
            "initiator",
            new Dictionary<string, string> { ["permission"] = "approved" });
        var denied = WorkflowExecutionAuthoritySnapshot.PartitionKey(
            "system",
            "initiator",
            new Dictionary<string, string> { ["permission"] = "denied" });

        Assert.NotEqual(first, second);
        Assert.NotEqual(approved, denied);
    }
}
