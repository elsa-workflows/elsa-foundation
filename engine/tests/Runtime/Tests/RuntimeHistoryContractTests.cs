using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class RuntimeHistoryContractTests
{
    [Fact]
    public void Opaque_identity_and_access_fields_do_not_alias_at_nulls_or_invalid_utf16()
    {
        Assert.NotEqual(RuntimeHistoryIdentity.CreateId("a\0b", "c", "d"), RuntimeHistoryIdentity.CreateId("a", "b\0c", "d"));
        Assert.NotEqual(RuntimeHistoryIdentity.CreateId("a", "b", "\ud800"), RuntimeHistoryIdentity.CreateId("a", "b", "\ud801"));
        Assert.NotEqual(RuntimeHistoryIdentity.CreateBinding([null]), RuntimeHistoryIdentity.CreateBinding([""]));
        Assert.NotEqual(RuntimeHistoryIdentity.CreateBinding(["a", "b"]), RuntimeHistoryIdentity.CreateBinding(["b", "a"]));
        Assert.NotEqual(RuntimeHistoryIdentity.CreateBinding(["\ud800"]), RuntimeHistoryIdentity.CreateBinding(["\ud801"]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public void History_queries_have_bounded_page_limits(int limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuntimeHistoryQuery("run", limit));
    }

    [Fact]
    public void Descendants_require_an_exact_execution_and_search_has_a_finite_bound()
    {
        Assert.Throws<ArgumentException>(() => new RuntimeHistoryQuery("run", includeDescendants: true));
        Assert.Throws<ArgumentException>(() => new RuntimeHistoryQuery("run", search: new('a', 257)));
        Assert.Throws<ArgumentException>(() => new RuntimeHistoryQuery("run", continuationToken: " "));
        var exact = new RuntimeHistoryQuery("run", activityExecutionId: "execution", includeDescendants: true, search: new('a', 256));
        Assert.Equal("execution", exact.ActivityExecutionId);
        Assert.Equal(100, exact.Limit);
    }

    [Fact]
    public void Provider_unavailability_preserves_its_cause_and_localizing_context()
    {
        var cause = new IOException("Provider unavailable");
        var failure = new RuntimeHistoryUnavailableException("run", "read-page", cause);

        Assert.Same(cause, failure.InnerException);
        Assert.Equal("run", failure.WorkflowExecutionId);
        Assert.Equal("read-page", failure.Operation);
    }

    [Fact]
    public void Provider_unavailability_requires_a_cause_and_localizing_context()
    {
        var cause = new IOException("Provider unavailable");
        Assert.Throws<ArgumentException>(() => new RuntimeHistoryUnavailableException(" ", "read-page", cause));
        Assert.Throws<ArgumentException>(() => new RuntimeHistoryUnavailableException("run", " ", cause));
        Assert.Throws<ArgumentNullException>(() => new RuntimeHistoryUnavailableException("run", "read-page", null!));
    }
}
