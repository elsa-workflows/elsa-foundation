using CShells.Lifecycle;
using Elsa.Weaver.Core.Proposals;
using Elsa.Weaver.Core.Sessions;
using Elsa.Weaver.Core.Storage;
using Elsa.Weaver.Core.Tools;
using Elsa.Weaver.Core.Turns;
using Elsa.Weaver.Policy;
using Elsa.Weaver.Storage;
using Elsa.Weaver.Turns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Weaver.Sessions;

/// <summary>
/// Durable recovery is supported only when the default owner participates with every default lifecycle service, keeps
/// the paused turn on its own session record, and writes through a record store that fences every write. A replaced
/// <see cref="IWeaverTurnStateStore"/> or a store that cannot fence is Unsupported: with the in-memory default it keeps the
/// in-process behaviour and bootstrap reports <c>unsupported</c>; with a durable store selected, <see cref="WeaverDurableRecoveryValidator"/>
/// fails shell activation.
/// </summary>
internal sealed class WeaverDurableRecovery(IServiceProvider services)
{
    public WeaverDurableRecoverySupport Evaluate()
    {
        var sessions = services.GetRequiredService<IWeaverSessionService>();
        var owner = WeaverSessionPolicyParticipation.SameOwner(sessions as InMemoryWeaverSessionService, sessions,
            services.GetRequiredService<IWeaverStreamingService>(),
            services.GetRequiredService<IWeaverToolInvoker>(),
            services.GetRequiredService<IWeaverProposalService>());
        return owner is not null && owner.RecordStore.SupportsFencing
            && services.GetRequiredService<IWeaverTurnStateStore>() is InMemoryWeaverTurnStateStore { Owner: { } pauses } && ReferenceEquals(pauses, owner)
            ? WeaverDurableRecoverySupport.Supported
            : WeaverDurableRecoverySupport.Unsupported;
    }

    /// <summary>Whether a record store other than the process-lifetime default is selected (for example, the EF store).</summary>
    public bool DurableStoreSelected => services.GetService<IWeaverSessionRecordStore>() is { } store and not InMemoryWeaverSessionRecordStore;

    /// <summary>
    /// What a restart does to this composition's sessions, as bootstrap reports it: <c>durable</c> (a durable store backs a
    /// supported composition), <c>processLifetime</c> (the in-memory default: sessions survive reloads while the process
    /// lives, and a restart ends them) or <c>unsupported</c> (the composition cannot recover its sessions).
    /// </summary>
    public string Describe() => Evaluate() == WeaverDurableRecoverySupport.Unsupported ? WeaverRecoveryModes.Unsupported
        : DurableStoreSelected ? WeaverRecoveryModes.Durable : WeaverRecoveryModes.ProcessLifetime;
}

/// <summary>Whether a restart can recover a composition's sessions.</summary>
internal enum WeaverDurableRecoverySupport
{
    Supported,
    Unsupported
}

/// <summary>The default <see cref="IWeaverRecoverySupport"/>: the composition's <see cref="WeaverDurableRecovery"/>.</summary>
internal sealed class DefaultWeaverRecoverySupport(WeaverDurableRecovery recovery) : IWeaverRecoverySupport
{
    public string Describe() => recovery.Describe();
}

/// <summary>
/// At shell activation, refuses a durable record store configured into a composition that cannot use it for recovery (a
/// replaced session, streaming, invoker, proposal or paused-turn service, or a store that cannot fence). Such a composition
/// would rehydrate sessions from the durable store while losing paused turns and claims, so it fails activation with a
/// clear diagnostic instead of running partly durable. A composition whose lifecycle services cannot be resolved here is
/// reported by its own consumer.
/// </summary>
internal sealed class WeaverDurableRecoveryValidator(IServiceScopeFactory scopes, ILogger<WeaverDurableRecoveryValidator>? logger = null) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool refused;
        try
        {
            using var scope = scopes.CreateScope();
            var recovery = scope.ServiceProvider.GetRequiredService<WeaverDurableRecovery>();
            refused = recovery.DurableStoreSelected && recovery.Evaluate() == WeaverDurableRecoverySupport.Unsupported;
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger?.LogDebug("Durable Weaver recovery support could not be evaluated at activation ({FailureType}).", failure.GetType().Name);
            return Task.CompletedTask;
        }
        if (refused)
            throw new InvalidOperationException(
                $"A durable '{nameof(IWeaverSessionRecordStore)}' is selected, but this composition cannot use it for durable recovery: the " +
                $"session, streaming, invoker and proposal services must be the default participants of one session owner, " +
                $"'{nameof(IWeaverTurnStateStore)}' must be the default, and the store must fence its writes. Remove the replacement, or do not " +
                "select a durable store.");
        return Task.CompletedTask;
    }
}
