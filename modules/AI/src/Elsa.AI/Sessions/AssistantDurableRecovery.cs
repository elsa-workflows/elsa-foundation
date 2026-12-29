using CShells.Lifecycle;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.Policy;
using Elsa.AI.Storage;
using Elsa.AI.Turns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.Sessions;

/// <summary>
/// Durable recovery is supported only when the default owner participates with every default lifecycle service, keeps
/// the paused turn on its own session record, and writes through a record store that fences every write. A replaced
/// <see cref="IAssistantTurnStateStore"/> or a store that cannot fence is Unsupported: with the in-memory default it keeps the
/// in-process behaviour and bootstrap reports <c>unsupported</c>; with a durable store selected, <see cref="AssistantDurableRecoveryValidator"/>
/// fails shell activation.
/// </summary>
internal sealed class AssistantDurableRecovery(IServiceProvider services)
{
    public AssistantDurableRecoverySupport Evaluate()
    {
        var sessions = services.GetRequiredService<IAssistantSessionService>();
        var owner = AssistantSessionPolicyParticipation.SameOwner(sessions as InMemoryAssistantSessionService, sessions,
            services.GetRequiredService<IAssistantStreamingService>(),
            services.GetRequiredService<IAssistantToolInvoker>(),
            services.GetRequiredService<IAssistantProposalService>());
        return owner is not null && owner.RecordStore.SupportsFencing
            && services.GetRequiredService<IAssistantTurnStateStore>() is InMemoryAssistantTurnStateStore { Owner: { } pauses } && ReferenceEquals(pauses, owner)
            ? AssistantDurableRecoverySupport.Supported
            : AssistantDurableRecoverySupport.Unsupported;
    }

    /// <summary>Whether a record store other than the process-lifetime default is selected (for example, the EF store).</summary>
    public bool DurableStoreSelected => services.GetService<IAssistantSessionRecordStore>() is { } store and not InMemoryAssistantSessionRecordStore;

    /// <summary>
    /// What a restart does to this composition's sessions, as bootstrap reports it: <c>durable</c> (a durable store backs a
    /// supported composition), <c>processLifetime</c> (the in-memory default: sessions survive reloads while the process
    /// lives, and a restart ends them) or <c>unsupported</c> (the composition cannot recover its sessions).
    /// </summary>
    public string Describe() => Evaluate() == AssistantDurableRecoverySupport.Unsupported ? AssistantRecoveryModes.Unsupported
        : DurableStoreSelected ? AssistantRecoveryModes.Durable : AssistantRecoveryModes.ProcessLifetime;
}

/// <summary>Whether a restart can recover a composition's sessions.</summary>
internal enum AssistantDurableRecoverySupport
{
    Supported,
    Unsupported
}

/// <summary>The default <see cref="IAssistantRecoverySupport"/>: the composition's <see cref="AssistantDurableRecovery"/>.</summary>
internal sealed class DefaultAssistantRecoverySupport(AssistantDurableRecovery recovery) : IAssistantRecoverySupport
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
internal sealed class AssistantDurableRecoveryValidator(IServiceScopeFactory scopes, ILogger<AssistantDurableRecoveryValidator>? logger = null) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool refused;
        try
        {
            using var scope = scopes.CreateScope();
            var recovery = scope.ServiceProvider.GetRequiredService<AssistantDurableRecovery>();
            refused = recovery.DurableStoreSelected && recovery.Evaluate() == AssistantDurableRecoverySupport.Unsupported;
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger?.LogDebug("Durable assistant recovery support could not be evaluated at activation ({FailureType}).", failure.GetType().Name);
            return Task.CompletedTask;
        }
        if (refused)
            throw new InvalidOperationException(
                $"A durable '{nameof(IAssistantSessionRecordStore)}' is selected, but this composition cannot use it for durable recovery: the " +
                $"session, streaming, invoker and proposal services must be the default participants of one session owner, " +
                $"'{nameof(IAssistantTurnStateStore)}' must be the default, and the store must fence its writes. Remove the replacement, or do not " +
                "select a durable store.");
        return Task.CompletedTask;
    }
}
