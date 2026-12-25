using Elsa.ActorFoundation.TestSupport;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Sdk;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelEventRelayShutdownTests
{
    [Fact]
    public async Task An_already_stopping_relay_does_not_open_an_operation_scope()
    {
        using var root = new ServiceCollection().BuildServiceProvider();
        var scopes = root.GetRequiredService<IServiceScopeFactory>();
        root.Dispose();
        var opened = 0;
        var relay = Relay(new ScopeFactory(() =>
        {
            opened++;
            return scopes.CreateScope();
        }));

        await relay.RunAsync(null!, new CancellationToken(canceled: true));

        Assert.Equal(0, opened);
    }

    [Fact]
    public async Task Stopping_while_opening_a_scope_treats_root_disposal_as_cancellation()
    {
        using var root = new ServiceCollection().BuildServiceProvider();
        var scopes = root.GetRequiredService<IServiceScopeFactory>();
        using var stop = new CancellationTokenSource();
        using var gate = new ScopeGate();
        var relay = Relay(new ScopeFactory(() =>
        {
            gate.Pause();
            return scopes.CreateScope();
        }));

        var running = Task.Run(() => relay.RunAsync(null!, stop.Token));
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            stop.Cancel();
            try { root.Dispose(); }
            finally { gate.Release(); }
        }

        await running.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Disposal_during_scope_use_remains_a_failure_even_while_stopping()
    {
        using var stop = new CancellationTokenSource();
        using var gate = new ScopeGate();
        var failure = new ObjectDisposedException("operation dependency");
        var relay = Relay(new ScopeFactory(() => new RefusingScope(() =>
        {
            gate.Pause();
            throw failure;
        })));

        var running = Task.Run(() => relay.RunAsync(null!, stop.Token));
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            stop.Cancel();
            gate.Release();
        }

        Assert.Same(failure, await Assert.ThrowsAsync<ObjectDisposedException>(
            () => running.WaitAsync(TimeSpan.FromSeconds(10))));
    }

    private static KernelEventPublicationRelay Relay(IServiceScopeFactory scopes) =>
        new(scopes, new(new PersistenceScope(PersistenceScope.DefaultValue), PersistenceScope.DefaultValue),
            ContractScopes.Bind(PersistenceScope.DefaultValue), new(), new([]),
            () => throw new XunitException("An interrupted relay must not bind event admission."),
            TimeProvider.System, NullLogger<KernelEventPublicationRelay>.Instance);

    private sealed class ScopeFactory(Func<IServiceScope> create) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => create();
    }

    private sealed class RefusingScope(Func<IServiceProvider> resolve) : IServiceScope
    {
        public IServiceProvider ServiceProvider => resolve();
        public void Dispose() { }
    }

    private sealed class ScopeGate : IDisposable
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _release = new();

        internal Task Entered => _entered.Task;

        internal void Pause()
        {
            _entered.TrySetResult();
            if (!_release.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("The relay scope gate was not released.");
        }

        internal void Release() => _release.Set();

        public void Dispose() => _release.Dispose();
    }
}
