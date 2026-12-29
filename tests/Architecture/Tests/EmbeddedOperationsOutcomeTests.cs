using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Architecture.Tests.EmbeddedOperationsFixture;

namespace Elsa.Architecture.Tests;

public sealed class EmbeddedOperationsOutcomeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_preview_never_authorizes_a_later_call_after_revocation(bool replacement)
    {
        var probe = new RotationProbe();
        await using var provider = CreateProvider(probe, replacement);
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;

        Assert.True(await Example.PreviewAsync(services, Input));
        Assert.Equal(1, probe.Checks);
        Assert.Empty(probe.Writes);
        probe.Permission = null;
        await Assert.ThrowsAsync<RotationDeniedException>(() => Example.RotateAsync(services, Input));

        Assert.Equal(2, probe.Checks);
        Assert.Equal(0, probe.Invocations);
        Assert.Empty(probe.Writes);
    }

    [Theory]
    [InlineData(RotationGrant.Unauthenticated, false)]
    [InlineData(RotationGrant.Denied, false)]
    [InlineData(RotationGrant.Granted, false)]
    [InlineData(RotationGrant.Unauthenticated, true)]
    [InlineData(RotationGrant.Denied, true)]
    [InlineData(RotationGrant.Granted, true)]
    public async Task An_attempt_checks_once_and_only_returns_a_revision_on_success(RotationGrant grant, bool replacement)
    {
        var probe = new RotationProbe();
        if (grant == RotationGrant.Unauthenticated)
            probe.Subject = null;
        if (grant == RotationGrant.Denied)
            probe.Permission = null;
        await using var provider = CreateProvider(probe, replacement);
        await using var scope = provider.CreateAsyncScope();

        var result = await Example.AttemptAsync(scope.ServiceProvider, Input);

        Assert.Equal(grant, result.Grant);
        Assert.Equal(1, probe.Checks);
        if (grant == RotationGrant.Granted)
        {
            Assert.Equal("v2", result.Revision);
            Assert.Equal(1, probe.Invocations);
            Assert.Equal(replacement ? "replacement" : "default", probe.Implementation);
            Assert.Equal(Input.Id, Assert.Single(probe.Writes));
        }
        else
        {
            Assert.Null(result.Revision);
            Assert.Equal(0, probe.Invocations);
            Assert.Empty(probe.Writes);
        }
        Assert.DoesNotContain(Input.Value, result.ToString());
    }

    [Theory]
    [InlineData(typeof(OperationCanceledException), false)]
    [InlineData(typeof(OperationCanceledException), true)]
    [InlineData(typeof(StaleRotationException), false)]
    [InlineData(typeof(StaleRotationException), true)]
    [InlineData(typeof(ArgumentException), false)]
    [InlineData(typeof(ArgumentException), true)]
    [InlineData(typeof(RotationStorageException), false)]
    [InlineData(typeof(RotationStorageException), true)]
    public async Task Ordinary_calls_and_attempts_preserve_non_authorization_failures(Type failure, bool attempt)
    {
        var probe = new RotationProbe();
        var input = Input;
        var cancellationToken = new CancellationToken(canceled: failure == typeof(OperationCanceledException));
        if (failure == typeof(StaleRotationException))
            input = input with { Revision = "v0" };
        if (failure == typeof(ArgumentException))
            input = input with { Value = "tiny" };
        if (failure == typeof(RotationStorageException))
            probe.StoreFailure = new IOException("Synthetic store unavailable.");

        await using var provider = CreateProvider(probe, replacement: true);
        await using var scope = provider.CreateAsyncScope();
        Task InvokeAsync() => attempt
            ? Example.AttemptAsync(scope.ServiceProvider, input, cancellationToken)
            : Example.RotateAsync(scope.ServiceProvider, input, cancellationToken);

        var exception = await Assert.ThrowsAsync(failure, InvokeAsync);

        if (exception is OperationCanceledException canceled)
            Assert.Equal(cancellationToken, canceled.CancellationToken);
        if (probe.StoreFailure is not null)
        {
            Assert.Same(probe.StoreFailure, exception.InnerException);
            Assert.Contains(input.Id, exception.Message);
        }
        Assert.Equal(1, probe.Checks);
        Assert.Equal(1, probe.Invocations);
        Assert.Empty(probe.Writes);
        Assert.DoesNotContain(input.Value, exception.ToString());
        Assert.DoesNotContain(input.Value, input.ToString());
        Assert.DoesNotContain(probe.Log, line => line.Contains(input.Value, StringComparison.Ordinal));
    }
}
