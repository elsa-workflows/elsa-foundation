using Elsa.Primitives.Exceptions;
using Xunit;

namespace Elsa.Primitives.Tests.Exceptions;

public sealed class DatabaseFailuresTests
{
    [Fact]
    public void A_timeout_is_temporary_however_deep_it_is_wrapped() =>
        Assert.True(DatabaseFailures.IsTemporary(new InvalidOperationException("Wrapped.", new InvalidOperationException("Transient.", new TimeoutException()))));

    /// <summary>A slow call to another service ends as a cancelled operation with a timeout inside. It says nothing about the database.</summary>
    [Fact]
    public void A_timeout_within_a_cancelled_operation_is_not() =>
        Assert.False(DatabaseFailures.IsTemporary(new HttpRequestException("Slow.", new TaskCanceledException("Too slow.", new TimeoutException()))));

    [Fact]
    public void A_defect_is_not() => Assert.False(DatabaseFailures.IsTemporary(new InvalidOperationException("A defect.")));
}
