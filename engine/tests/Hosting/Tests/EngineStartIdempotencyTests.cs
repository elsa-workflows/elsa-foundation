using Xunit;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Engine.Hosting;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EngineStartIdempotencyTests
{
    [Fact]
    public void The_same_tenant_artifact_and_key_derive_the_same_operation()
    {
        var operation = EngineStartIdempotency.OperationId("default", "artifact-1", "order-42");

        Assert.Equal(operation, EngineStartIdempotency.OperationId("default", "artifact-1", "order-42"));
        Assert.StartsWith("execute-key/1:", operation, StringComparison.Ordinal);
        Assert.Equal("execute-key/1:".Length + 64, operation.Length);
    }

    [Theory]
    [InlineData("other", "artifact-1", "order-42")]
    [InlineData("default", "artifact-2", "order-42")]
    [InlineData("default", "artifact-1", "order-43")]
    public void A_different_tenant_artifact_or_key_derives_another_operation(string tenant, string artifact, string key) =>
        Assert.NotEqual(EngineStartIdempotency.OperationId("default", "artifact-1", "order-42"),
            EngineStartIdempotency.OperationId(tenant, artifact, key));

    [Fact]
    public void Parts_that_join_to_the_same_text_derive_different_operations() =>
        // Joined with their separators alone, both read "a\nb\nc\nk". The length prefixes keep them apart.
        Assert.NotEqual(EngineStartIdempotency.OperationId("a\nb", "c", "k"), EngineStartIdempotency.OperationId("a", "b\nc", "k"));

    [Theory]
    [InlineData("k")]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("!~:/?#[]@$&'()*+,;=")]
    public void Visible_ascii_keys_are_accepted(string key) => EngineStartIdempotency.Validate(key);

    [Fact]
    public void A_key_at_the_bound_and_no_key_are_accepted()
    {
        EngineStartIdempotency.Validate(new string('k', EngineStartIdempotency.MaxKeyLength));
        EngineStartIdempotency.Validate(null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("tab\there")]
    [InlineData("naïve")]
    [InlineData("line\nbreak")]
    public void Invalid_keys_are_refused_as_input(string key) => AssertRefused(key);

    [Fact]
    public void A_key_longer_than_the_bound_is_refused() => AssertRefused(new string('k', EngineStartIdempotency.MaxKeyLength + 1));

    private static void AssertRefused(string key)
    {
        var refusal = Assert.Throws<WorkflowExecutableStartRejectedException>(() => EngineStartIdempotency.Validate(key));
        Assert.Equal(WorkflowExecutableStartRejectionCategory.Input, refusal.Category);
        Assert.Equal(EngineStartIdempotency.InvalidKeyReason, refusal.ReasonCode);
        Assert.Throws<ArgumentException>(() => EngineStartIdempotency.OperationId("default", "artifact-1", key));
    }
}
