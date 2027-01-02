using Elsa.Activities;
using Elsa.Activities.Composition;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Workflows.Design.Composition;

/// <summary>Scoped authoring service. An inspection never activates activities or evaluates user expressions.</summary>
public interface IActivityComposition
{
    IReadOnlyList<BooleanCharacteristic> Definitions { get; }
    IReadOnlyList<RejectedDeclaration> Rejected { get; }
    Task<Inspection> InspectAsync(ActivityNode root, CancellationToken cancellationToken = default);
}

/// <summary>Configures external declarations and hard slot requirements for the current host scope.</summary>
public sealed class ActivityCompositionOptions
{
    internal List<SlotRequirement> Requirements { get; } = [];
    internal CompositionCatalog Catalog { get; } = new();

    public ActivityCompositionOptions Define<T>() where T : BooleanCharacteristic, new()
    {
        Catalog.Define<T>();
        return this;
    }

    public ActivityCompositionOptions Trust(string provider, Declarations facts)
    {
        Catalog.Add(provider, facts).Trust(provider);
        return this;
    }

    public ActivityCompositionOptions Select<T>(ActivityVersionKey activity, string provider) where T : BooleanCharacteristic
    {
        Catalog.Select<T>(activity, provider);
        return this;
    }

    /// <summary>Apply a hard requirement to each authored child in the named slot of this registered container.</summary>
    public ActivityCompositionOptions Require<TContainer, TCharacteristic>(string slot, bool expected)
        where TContainer : class, IActivityImplementation
        where TCharacteristic : BooleanCharacteristic, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        Requirements.Add(new(typeof(TContainer), slot, new TCharacteristic(), expected ? Answer.Yes : Answer.No));
        return this;
    }
}

internal sealed record SlotRequirement(Type Container, string Slot, BooleanCharacteristic Definition, Answer Expected);

public static class ActivityCompositionExtensions
{
    /// <summary>Opt in on a design host with the CLR activity catalog and normal draft validation services.</summary>
    public static IServiceCollection AddActivityComposition(this IServiceCollection services,
        Action<ActivityCompositionOptions>? configure = null)
    {
        if (configure != null) services.AddSingleton(configure);
        services.TryAddScoped<IActivityStructureService, DefaultActivityStructureService>();
        services.TryAddScoped<ActivityProjection>();
        services.TryAddScoped<RegisteredContracts>();
        services.TryAddScoped<ActivityInspector>();
        services.TryAddScoped<IActivityComposition>(sp => sp.GetRequiredService<ActivityInspector>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDraftValidator, CompositionDraftValidator>());
        return services;
    }
}
