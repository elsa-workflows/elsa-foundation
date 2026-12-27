using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities;

/// <summary>Registers activity classes and sources in the composing host's service collection.</summary>
public static class ActivityServiceCollectionExtensions
{
    public static IServiceCollection AddActivity<TActivity>(this IServiceCollection services,
        Action<ActivityRegistrationOptions>? configure = null) where TActivity : class, IActivityImplementation
    {
        var implementationType = typeof(TActivity);
        var descriptor = ActivityClassDescriptor.Describe(implementationType);
        var create = ActivatorUtilities.CreateFactory<TActivity>(Type.EmptyTypes);
        var options = new ActivityRegistrationOptions();
        configure?.Invoke(options);
        var availability = options.Availability;
        var capabilityRefusal = options.CapabilityRefusal;
        var prefix = options.KeyPrefix;
        var beforeExecution = options.BeforeExecution;
        var usesInvocationIdentity = options.UsesInvocationIdentity;
        var lowercaseResultMaps = options.LowercaseResultMaps;
        var preservingResultPaths = options.PreservingResultPaths;
        services.AddScoped(provider =>
        {
            // A refusal by the host's services holds whatever capabilities a run selects.
            var serviceRefusal = availability?.Invoke(provider);
            return new ActivityRegistration(implementationType, descriptor, scope => create(scope, null),
                serviceRefusal ?? capabilityRefusal?.Invoke(provider.GetService<ActivityRuntimeCapabilities>() ?? new()), prefix)
            {
                CapabilityRefusal = serviceRefusal is null ? capabilityRefusal : null,
                BeforeExecution = beforeExecution,
                UsesInvocationIdentity = usesInvocationIdentity,
                LowercaseResultMaps = lowercaseResultMaps,
                PreservingResultPaths = preservingResultPaths
            };
        });
        return services.AddActivityRegistry();
    }

    public static IServiceCollection AddActivitySource<TSource>(this IServiceCollection services)
        where TSource : class, IActivitySource
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivitySource, TSource>());
        return services.AddActivityRegistry();
    }

    public static IServiceCollection AddActivityRegistry(this IServiceCollection services)
    {
        services.TryAddScoped<IActivityRegistry, ActivityRegistry>();
        services.TryAddSingleton<ActivityKeyRegistry>();
        return services;
    }

    public static IServiceCollection AddActivityKeys(this IServiceCollection services, string prefix,
        bool allowsTestDelivery = false, bool tracksResumption = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        services.AddSingleton(new ActivityKeyNamespace(prefix, allowsTestDelivery, tracksResumption));
        return services.AddActivityRegistry();
    }
}

/// <summary>Host-specific availability and event-key settings for an activity registration.</summary>
public sealed class ActivityRegistrationOptions
{
    internal Func<IServiceProvider, string?>? Availability { get; private set; }
    internal Func<ActivityRuntimeCapabilities, string?>? CapabilityRefusal { get; private set; }
    public string? KeyPrefix { get; set; }
    public ActivityPreExecutionCheck? BeforeExecution { get; set; }
    public bool UsesInvocationIdentity { get; set; }

    /// <summary>Names the event-key prefix the activity uses.</summary>
    public void UsesKeys(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        KeyPrefix = prefix;
    }

    internal IReadOnlyList<string> LowercaseResultMaps { get; private set; } = [];

    /// <summary>
    /// Names the maps of the result, each by its path, whose keys the activity writes in lower case, so that a read of
    /// one of their keys finds it whatever its case.
    /// </summary>
    public void StoresLowercaseKeysIn(params string[] resultPaths)
    {
        ArgumentNullException.ThrowIfNull(resultPaths);
        LowercaseResultMaps = resultPaths;
    }

    internal IReadOnlyList<string> PreservingResultPaths { get; private set; } = [];

    /// <summary>
    /// Names the optional outputs, each by its path in the result, whose absence leaves the variables they are stored in
    /// unchanged. Without this, storing an absent output stores null.
    /// </summary>
    public void KeepsVariablesWithout(params string[] resultPaths)
    {
        ArgumentNullException.ThrowIfNull(resultPaths);
        PreservingResultPaths = resultPaths;
    }

    /// <summary>
    /// Returns the author-facing refusal reason, or null when the host can run the activity. Of several checks, the first
    /// that refuses gives the reason.
    /// </summary>
    public void UnavailableWhen(Func<IServiceProvider, string?> availability)
    {
        ArgumentNullException.ThrowIfNull(availability);
        var previous = Availability;
        Availability = previous is null ? availability : provider => previous(provider) ?? availability(provider);
    }

    /// <summary>Refuses the activity with an author-facing reason on a host that lacks a capability. Several requirements add up.</summary>
    public void UnavailableWithout(Func<ActivityRuntimeCapabilities, bool> capability, string reason)
    {
        ArgumentNullException.ThrowIfNull(capability);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var previous = CapabilityRefusal;
        CapabilityRefusal = capabilities => previous?.Invoke(capabilities) ?? (capability(capabilities) ? null : reason);
    }
}
