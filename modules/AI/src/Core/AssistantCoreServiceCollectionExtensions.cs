using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Feedback;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Prompts;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.Events.Core.Extensions;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.AI.Core;

public static class AssistantCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the assistant with process-local defaults. Add one <see cref="IAssistantProvider"/>, and replace
    /// <see cref="IAssistantToolAuthorizer"/>, which denies every tool until the host supplies its own.
    /// </summary>
    public static IServiceCollection AddAssistantCore(this IServiceCollection services)
    {
        var registrationValidator = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(AssistantRegistrationValidator))
            ?.ImplementationInstance as AssistantRegistrationValidator;
        if (registrationValidator is null || !registrationValidator.Owns(services))
        {
            // Shells copy root registrations. Validate this collection, never its parent's metadata.
            registrationValidator = new AssistantRegistrationValidator(services);
            services.Replace(ServiceDescriptor.Singleton(registrationValidator));
        }
        services.TryAddSingleton<AssistantDurableRecoveryValidator>();
        services.TryAddSingleton<AssistantLifecycle>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AssistantLifecycle>(provider => provider.GetRequiredService<AssistantLifecycle>()));
        services.TryAddEventHandler<AssistantContextCollecting, CollectAssistantContext>();
        services.TryAddEventHandler<AssistantCapabilitiesCollecting, CollectAssistantCapabilities>();
        services.TryAddEventHandler<AssistantToolsCollecting, CollectAssistantTools>();
        services.TryAddScoped<IAssistantPolicyEvaluator, DefaultAssistantPolicyEvaluator>();
        services.TryAddScoped<IAssistantContextSanitizer, DefaultAssistantContextSanitizer>();
        services.TryAddScoped<IAssistantContextCollector>(AssistantRegistrationValidator.Create<DefaultAssistantContextCollector>);
        services.TryAddScoped<IAssistantCapabilityCatalog, DefaultAssistantCapabilityCatalog>();
        // Preview: the owner writes through the record store; at most one store is registered (validated).
        // A durable store is chosen with SelectAssistantSessionRecordStore, which replaces only this default.
        AssistantPersistenceSelection.TryAddDefaultSessionRecordStore(services, sp => new InMemoryAssistantSessionRecordStore(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IAssistantSessionService, InMemoryAssistantSessionService>();
        // The process-wide store holds data only; current authority/tools are resolved by scoped facades.
        services.TryAddSingleton<InMemoryAssistantProposalStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<AssistantPreparedInvocationResolver>(AssistantRegistrationValidator.Create<AssistantPreparedInvocationResolver>);
        services.TryAddScoped<IAssistantProposalService>(AssistantRegistrationValidator.Create<InMemoryAssistantProposalService>);
        services.TryAddScoped<IAssistantActionProposalExecutor>(AssistantRegistrationValidator.Create<DefaultAssistantActionProposalExecutor>);
        services.TryAddScoped<IAssistantToolAuthorizer, UnavailableAssistantToolAuthorizer>();
        services.TryAddSingleton<InMemoryAssistantAuditStore>();
        // Preview: the sink, reader and ownership are one store's facets; the session owner associates ownership with
        // the same store. A durable store is chosen with SelectAssistantAuditStore, which replaces the three together.
        AssistantPersistenceSelection.TryAddDefaultAuditStore<InMemoryAssistantAuditStore>(services);
        services.TryAddSingleton<IAssistantFeedbackService, InMemoryAssistantFeedbackService>();
        // Scoped so tools may depend on per-request services without being captured by a singleton.
        services.TryAddScoped<IAssistantToolRegistry, DefaultAssistantToolRegistry>();
        services.TryAddSingleton<IAssistantTurnRegistry, AssistantTurnRegistry>();
        // The default keeps the paused turn on the default owner's session record; any other session service gets a local map.
        services.TryAddSingleton<IAssistantTurnStateStore>(sp => new InMemoryAssistantTurnStateStore(sp.GetRequiredService<IAssistantSessionService>() as InMemoryAssistantSessionService));
        services.AddOptions<AssistantTurnOptions>();
        services.AddOptions<AssistantContextOptions>().Validate(options => options.SourceTimeout > TimeSpan.Zero
            && options.SourceTimeout <= TimeSpan.FromMilliseconds(uint.MaxValue - 1),
            "The context source timeout must be positive and within the supported finite timer range.");
        services.TryAddScoped<IAssistantToolInvoker>(AssistantRegistrationValidator.Create<DefaultAssistantToolInvoker>);
        services.TryAddScoped<AssistantPromptDelivery>();
        services.TryAddScoped<AssistantTurnAdmission>();
        services.TryAddScoped<AssistantTurnJournal>();
        services.TryAddScoped<AssistantTurnPreparation>();
        services.TryAddScoped<IAssistantStreamingService>(AssistantRegistrationValidator.Create<DefaultAssistantTurnOrchestrator>);
        // Preview: scoped because participation is checked against the scoped lifecycle services.
        services.TryAddScoped<IAssistantSessionPolicyService>(AssistantRegistrationValidator.Create<DefaultAssistantSessionPolicyService>);
        services.TryAddScoped<AssistantDurableRecovery>();
        services.TryAddScoped<IAssistantRecoverySupport, DefaultAssistantRecoverySupport>();
        services.TryAddScoped<IAssistantProviderRegistry, DefaultAssistantProviderRegistry>();

        return services;
    }
}
