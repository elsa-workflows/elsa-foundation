using CShells.Lifecycle;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Contributions;

/// <summary>Checks replacement metadata at shell activation and before default authorized paths resolve.</summary>
internal sealed class AssistantRegistrationValidator(IServiceCollection registrations) : IShellInitializer
{
    internal bool Owns(IServiceCollection collection) => ReferenceEquals(registrations, collection);

    // The audit sink, reader and ownership are one store's facets; a durable replacement replaces all three together.
    private static readonly Type[] AuditTrio = [typeof(IAssistantAuditSink), typeof(IAssistantAuditReader), typeof(IAssistantAuditOwnership)];

    public void Validate()
    {
        var count = registrations.Count(descriptor => descriptor.ServiceType == typeof(IAssistantToolAuthorizer));
        if (count != 1)
            throw new InvalidOperationException($"Assistant replacement contract '{typeof(IAssistantToolAuthorizer).FullName}' requires exactly one registration, but found {count}. Use services.Replace(...) to replace its existing implementation.");
        count = registrations.Count(descriptor => descriptor.ServiceType == typeof(IAssistantSessionRecordStore));
        if (count > 1)
            throw new InvalidOperationException($"Assistant replacement contract '{typeof(IAssistantSessionRecordStore).FullName}' allows at most one registration, but found {count}. Select a replacement with services.SelectAssistantSessionRecordStore(...), which replaces the existing default.");
        count = registrations.Count(descriptor => descriptor.ServiceType == typeof(IAssistantRecoverySupport));
        if (count > 1)
            throw new InvalidOperationException($"Assistant replacement contract '{typeof(IAssistantRecoverySupport).FullName}' allows at most one registration, but found {count}. Replace the existing default instead of adding another.");
        foreach (var contract in AuditTrio)
        {
            count = registrations.Count(descriptor => descriptor.ServiceType == contract);
            if (count > 1)
                throw new InvalidOperationException($"Assistant replacement contract '{contract.FullName}' allows at most one registration, but found {count}. Select the audit sink, reader and ownership together with services.SelectAssistantAuditStore(...), which replaces the three defaults at once.");
        }
    }

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate();
        return Task.CompletedTask;
    }

    internal static T Create<T>(IServiceProvider services) where T : class
    {
        services.GetRequiredService<AssistantRegistrationValidator>().Validate();
        return ActivatorUtilities.CreateInstance<T>(services);
    }
}
