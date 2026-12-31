using Elsa.Foundation.Identity.Core.Authorization;
using Xunit;

namespace Elsa.Architecture.Analyzers.Tests;

public sealed class ProtectedServiceExecutionTests
{
    private readonly RecordingCatalog _catalog = new();
    private readonly ICatalog _service;

    public ProtectedServiceExecutionTests() => _service = new ProtectedCatalog(_catalog, _catalog);

    [Fact]
    public async Task Denial_stops_the_call_before_the_implementation_runs()
    {
        await Assert.ThrowsAsync<PermissionDeniedException>(() => _service.FindAsync("tenant", "item"));

        Assert.Equal(1, _catalog.Checks);
        Assert.Equal(0, _catalog.Reads);
    }

    [Fact]
    public async Task Can_never_reads_and_a_later_call_checks_again()
    {
        _catalog.Decision = OperationAuthorization.Granted;
        Assert.True(await _service.Can.FindAsync("tenant", "item"));
        Assert.Equal(0, _catalog.Reads);

        _catalog.Decision = OperationAuthorization.AuthenticationRequired;
        await Assert.ThrowsAsync<AuthenticationRequiredException>(() => _service.FindAsync("tenant", "item"));

        Assert.Equal(2, _catalog.Checks);
        Assert.Equal(0, _catalog.Reads);
    }

    [Theory]
    [InlineData(OperationAuthorization.Forbidden)]
    [InlineData(OperationAuthorization.AuthenticationRequired)]
    [InlineData(OperationAuthorization.Granted)]
    public async Task Try_checks_once_and_only_reads_when_granted(OperationAuthorization decision)
    {
        _catalog.Decision = decision;
        var attempt = await _service.Try.FindAsync("tenant", "item");

        Assert.Equal(decision, attempt.Status);
        Assert.Equal(1, _catalog.Checks);
        if (decision == OperationAuthorization.Granted)
        {
            Assert.Equal(1, _catalog.Reads);
            Assert.Equal("tenant/item", attempt.Value);
        }
        else
        {
            Assert.Equal(0, _catalog.Reads);
            Assert.Throws<InvalidOperationException>(() => attempt.Value);
        }
    }

    [Fact]
    public async Task Prior_cancellation_stops_both_the_policy_and_the_operation()
    {
        var canceled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.FindAsync("tenant", "item", canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.Can.FindAsync("tenant", "item", canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.Try.FindAsync("tenant", "item", canceled));

        Assert.Equal(0, _catalog.Checks);
        Assert.Equal(0, _catalog.Reads);
    }

    [Fact]
    public async Task Cancellation_during_authorization_stops_a_granted_operation()
    {
        using var cancellation = new CancellationTokenSource();
        _catalog.Decision = OperationAuthorization.Granted;
        _catalog.DuringCheck = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _service.Try.FindAsync("tenant", "item", cancellation.Token));

        Assert.Equal(1, _catalog.Checks);
        Assert.Equal(0, _catalog.Reads);
    }
}

[ProtectedService(typeof(ICatalogOperations), typeof(RecordingCatalog))]
internal partial interface ICatalog
{
    [RequiresPermission("catalog:read"), GenerateTry]
    Task<string> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default);
}

internal interface ICatalogOperations
{
    Task<string> FindAsync(string tenantId, string name, CancellationToken cancellationToken);
}

internal sealed class RecordingCatalog : ICatalogOperations
{
    public OperationAuthorization Decision { get; set; }
    public Action? DuringCheck { get; set; }
    public int Checks { get; private set; }
    public int Reads { get; private set; }

    public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string name, CancellationToken cancellationToken)
    {
        Checks++;
        Assert.Equal(("catalog:read", "tenant", "item"), (permission, tenantId, name));
        DuringCheck?.Invoke();
        return Task.FromResult(Decision);
    }

    public Task<string> FindAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult($"{tenantId}/{name}");
    }
}
