using Xunit;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.KernelHosting;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelStartIdempotencyTests
{
    [Fact]
    public void The_same_tenant_artifact_and_key_derive_the_same_operation()
    {
        var operation = KernelStartIdempotency.OperationId("default", "artifact-1", "order-42");

        Assert.Equal(operation, KernelStartIdempotency.OperationId("default", "artifact-1", "order-42"));
        Assert.StartsWith("execute-key/1:", operation, StringComparison.Ordinal);
        Assert.Equal("execute-key/1:".Length + 64, operation.Length);
    }

    [Theory]
    [InlineData("other", "artifact-1", "order-42")]
    [InlineData("default", "artifact-2", "order-42")]
    [InlineData("default", "artifact-1", "order-43")]
    public void A_different_tenant_artifact_or_key_derives_another_operation(string tenant, string artifact, string key) =>
        Assert.NotEqual(KernelStartIdempotency.OperationId("default", "artifact-1", "order-42"),
            KernelStartIdempotency.OperationId(tenant, artifact, key));

    [Fact]
    public void Parts_that_join_to_the_same_text_derive_different_operations() =>
        // Joined with their separators alone, both read "a\nb\nc\nk". The length prefixes keep them apart.
        Assert.NotEqual(KernelStartIdempotency.OperationId("a\nb", "c", "k"), KernelStartIdempotency.OperationId("a", "b\nc", "k"));

    [Theory]
    [InlineData("k")]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("!~:/?#[]@$&'()*+,;=")]
    public void Visible_ascii_keys_are_accepted(string key) => KernelStartIdempotency.Validate(key);

    [Fact]
    public void A_key_at_the_bound_and_no_key_are_accepted()
    {
        KernelStartIdempotency.Validate(new string('k', KernelStartIdempotency.MaxKeyLength));
        KernelStartIdempotency.Validate(null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("tab\there")]
    [InlineData("naïve")]
    [InlineData("line\nbreak")]
    public void Invalid_keys_are_refused_as_input(string key) => AssertRefused(key);

    [Fact]
    public void A_key_longer_than_the_bound_is_refused() => AssertRefused(new string('k', KernelStartIdempotency.MaxKeyLength + 1));

    private static void AssertRefused(string key)
    {
        var refusal = Assert.Throws<WorkflowExecutableStartRejectedException>(() => KernelStartIdempotency.Validate(key));
        Assert.Equal(WorkflowExecutableStartRejectionCategory.Input, refusal.Category);
        Assert.Equal(KernelStartIdempotency.InvalidKeyReason, refusal.ReasonCode);
        Assert.Throws<ArgumentException>(() => KernelStartIdempotency.OperationId("default", "artifact-1", key));
    }
}
