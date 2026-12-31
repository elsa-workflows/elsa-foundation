using Elsa.Studio.Dashboard.Core.Authoring;
using Elsa.Studio.Dashboard.Core.Query;
using Elsa.Studio.Dashboard.Core.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Studio.Dashboard.Core;

public static class DashboardRegistration
{
    private static readonly ServiceDescriptor DefaultResources = ServiceDescriptor.Scoped<IDashboardResourceService, DashboardResourceService>();
    private static readonly ServiceDescriptor DefaultValidator = ServiceDescriptor.Scoped<IDashboardDefinitionValidator, DashboardDefinitionValidator>();
    private static readonly ServiceDescriptor UnavailableValidator = ServiceDescriptor.Scoped<IDashboardDefinitionValidator, UnavailableDashboardDefinitionValidator>();

    /// <summary>Registers native queries and saved definitions. The host supplies events and storage.</summary>
    public static IServiceCollection AddDashboardManagement(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Validate(services, requireDefaults: false);
        services.AddDashboardQueries();
        services.Remove(UnavailableValidator);
        services.TryAdd(DefaultValidator);
        return services.AddDashboardResources();
    }

    /// <summary>Registers saved definitions. With no validator, writes and disclosure of definitions are refused.</summary>
    public static IServiceCollection AddDashboardResources(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Check(services, typeof(IDashboardResourceService));
        Check(services, typeof(IDashboardDefinitionValidator));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAdd(DefaultResources);
        services.TryAdd(UnavailableValidator);
        return services;
    }

    /// <summary>Selects one scoped implementation for saved definitions.</summary>
    public static IServiceCollection UseDashboardResourceService<TService>(this IServiceCollection services)
        where TService : class, IDashboardResourceService =>
        Select(services, ServiceDescriptor.Scoped<IDashboardResourceService, TService>(), DefaultResources);

    /// <summary>Replaces either built-in validator with the host's scoped choice.</summary>
    public static IServiceCollection UseDashboardDefinitionValidator<TValidator>(this IServiceCollection services)
        where TValidator : class, IDashboardDefinitionValidator =>
        Select(services, ServiceDescriptor.Scoped<IDashboardDefinitionValidator, TValidator>(), DefaultValidator, UnavailableValidator);

    /// <summary>Checks completed management registrations without constructing request services.</summary>
    public static void ValidateDashboardManagement(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Validate(services, requireDefaults: true);
    }

    private static void Validate(IServiceCollection services, bool requireDefaults)
    {
        Check(services, typeof(IDashboardQueryService), requireDefaults);
        Check(services, typeof(IDashboardResourceService), requireDefaults);
        Check(services, typeof(IDashboardDefinitionValidator), requireDefaults, requireDefaults ? null : UnavailableValidator);
        Check(services, typeof(IDashboardResourceStore));
        Check(services, typeof(IDashboardActorContext));
        Check(services, typeof(IDashboardAudienceDirectory));
        Check(services, typeof(IDashboardAuthoringService));
    }

    internal static void Check(IServiceCollection services, Type contract, bool required = false, ServiceDescriptor? ignored = null)
    {
        var count = services.Count(descriptor =>
            !descriptor.IsKeyedService && descriptor.ServiceType == contract && descriptor != ignored);
        if (count > 1 || required && count == 0)
            throw new InvalidOperationException($"{(required ? "Exactly one" : "At most one")} {contract.Name} must be registered for Dashboard Management; found {count}.");
    }

    internal static IServiceCollection Select(IServiceCollection services, ServiceDescriptor selection, params ServiceDescriptor[] defaults)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == selection.ServiceType && !defaults.Contains(descriptor)))
            throw new InvalidOperationException($"Dashboard already has an explicit {selection.ServiceType.Name} selection.");

        foreach (var descriptor in defaults)
            services.Remove(descriptor);
        services.Add(selection);
        return services;
    }
}

internal sealed class UnavailableDashboardDefinitionValidator : IDashboardDefinitionValidator
{
    public ValueTask ValidateAsync(DashboardActor actor, DashboardQueryRequest definition, CancellationToken cancellationToken = default) =>
        ValueTask.FromException(new DashboardResourceException("unavailable", "Question validation is not configured."));
    public ValueTask<bool> CanDiscloseAsync(DashboardActor actor, DashboardQueryRequest definition, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
}
