using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Decisions.Core;

public static class DecisionsServiceCollectionExtensions
{
    // Descriptor identity distinguishes our defaults from an explicit choice of DecisionEngine.
    private static readonly ServiceDescriptor DefaultCompiler = ServiceDescriptor.Scoped<IDecisionCompiler, DecisionEngine>();
    private static readonly ServiceDescriptor DefaultEvaluator = ServiceDescriptor.Scoped<IDecisionEvaluator, DecisionEngine>();

    /// <summary>Registers the default scoped compiler and evaluator, preserving a single host selection.</summary>
    public static IServiceCollection AddDecisions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        RejectDuplicates(services, DefaultCompiler);
        RejectDuplicates(services, DefaultEvaluator);
        services.TryAdd(DefaultCompiler);
        services.TryAdd(DefaultEvaluator);
        return services;
    }

    /// <summary>Selects the scoped compiler before or after AddDecisions. A second selection is an error.</summary>
    public static IServiceCollection UseDecisionCompiler<TCompiler>(this IServiceCollection services)
        where TCompiler : class, IDecisionCompiler =>
        Select(services, DefaultCompiler, ServiceDescriptor.Scoped<IDecisionCompiler, TCompiler>());

    /// <summary>Selects the scoped evaluator before or after AddDecisions. A second selection is an error.</summary>
    public static IServiceCollection UseDecisionEvaluator<TEvaluator>(this IServiceCollection services)
        where TEvaluator : class, IDecisionEvaluator =>
        Select(services, DefaultEvaluator, ServiceDescriptor.Scoped<IDecisionEvaluator, TEvaluator>());

    private static IServiceCollection Select(IServiceCollection services, ServiceDescriptor fallback, ServiceDescriptor selection)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (Registrations(services, fallback).Any(registration => registration != fallback))
            throw MultipleSelections(fallback);

        services.Remove(fallback);
        services.Add(selection);
        return services;
    }

    private static void RejectDuplicates(IServiceCollection services, ServiceDescriptor fallback)
    {
        if (Registrations(services, fallback).Skip(1).Any())
            throw MultipleSelections(fallback);
    }

    private static IEnumerable<ServiceDescriptor> Registrations(IServiceCollection services, ServiceDescriptor fallback) =>
        services.Where(registration => !registration.IsKeyedService && registration.ServiceType == fallback.ServiceType);

    private static InvalidOperationException MultipleSelections(ServiceDescriptor fallback) =>
        new($"Multiple selections of {fallback.ServiceType.Name} are not supported.");
}
