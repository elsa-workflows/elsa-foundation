using Elsa.Activities.Design.Core.Contracts;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Mappings;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa3.Mapping.Tests.Support;

/// <summary>
/// The Elsa 3 conversion as the <c>Elsa3Mapping</c> feature registers it, over a given activity catalog. Tests resolve
/// the converter from these registrations, so they also prove the feature's wiring.
/// </summary>
internal static class ConversionServices
{
    public static ServiceProvider Create(IActivityDefinitionLookup catalog, Elsa3MappingFeature? feature = null, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(catalog);
        if (catalog is Elsa.Activities.Design.Persistence.Core.Stores.IActivityDefinitionVersionStore store)
            services.AddSingleton(store);
        services.AddSingleton(TypeRegistry());
        services.AddSingleton(SerializationServices.ObjectConverter());
        // The converter checks converted scripts with the JavaScript strategy (the feature depends on JavaScriptExpressions).
        new Elsa.Expressions.JavaScript.JavaScriptFeature().ConfigureServices(services);
        (feature ?? new Elsa3MappingFeature { SourceHttpTimeout = TimeSpan.FromSeconds(100) }).ConfigureServices(services);
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>Converts <paramref name="definition"/> against <paramref name="catalog"/> in a fresh conversion scope.</summary>
    public static async Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(
        IActivityDefinitionLookup catalog,
        Elsa3WorkflowDefinition definition,
        bool isReusable = false,
        Elsa3MappingFeature? feature = null,
        Action<IServiceCollection>? configure = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? dispatchTargetInputs = null,
        IReadOnlyDictionary<string, Elsa3ActivityExactReplacement>? replacements = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? bulkDispatchTargetInputs = null)
    {
        await using var provider = Create(catalog, feature, configure);
        await using var scope = provider.CreateAsyncScope();
        var converter = scope.ServiceProvider.GetRequiredService<IElsa3DefinitionConverter>();
        return await converter.ConvertAsync(new Elsa3ConversionRequest(definition, isReusable, replacements, dispatchTargetInputs: dispatchTargetInputs, bulkDispatchTargetInputs: bulkDispatchTargetInputs));
    }

    /// <summary>The JavaScript feature's .NET-usage analysis, as a host composes it.</summary>
    public static Elsa.Expressions.JavaScript.Core.Contracts.IJavaScriptDotNetUsageAnalyzer DotNetUsageAnalyzer()
    {
        var services = new ServiceCollection();
        new Elsa.Expressions.JavaScript.JavaScriptFeature().ConfigureServices(services);
        return services.BuildServiceProvider().GetRequiredService<Elsa.Expressions.JavaScript.Core.Contracts.IJavaScriptDotNetUsageAnalyzer>();
    }

    public static IWellKnownTypeRegistry TypeRegistry()
    {
        var registry = SerializationServices.TypeRegistry();
        registry.RegisterType(typeof(string), "String");
        registry.RegisterType(typeof(System.Text.Json.JsonElement), "Any");
        // The primitives a host seeds from its type descriptors; a variable's starting value converts only to a known type.
        registry.RegisterType(typeof(int), "Int32");
        registry.RegisterType(typeof(long), "Int64");
        registry.RegisterType(typeof(double), "Double");
        registry.RegisterType(typeof(decimal), "Decimal");
        registry.RegisterType(typeof(bool), "Boolean");
        registry.RegisterType(typeof(DateTime), "DateTime");
        registry.RegisterType(typeof(DateTimeOffset), "DateTimeOffset");
        registry.RegisterType(typeof(DateOnly), "DateOnly");
        registry.RegisterType(typeof(Guid), "Guid");
        return registry;
    }

    /// <summary>A definition whose root is <paramref name="root"/>.</summary>
    public static Elsa3WorkflowDefinition Definition(
        Elsa3Activity root,
        string id = "definition-1",
        IEnumerable<Elsa3Variable>? variables = null,
        IEnumerable<Elsa3WorkflowArgumentDefinition>? outputs = null) => new()
    {
        Id = $"{id}-v1",
        DefinitionId = id,
        Name = id,
        Description = $"Conversion fixture {id}.",
        CreatedAt = DateTimeOffset.UnixEpoch,
        Version = 1,
        Variables = (variables ?? []).ToList(),
        Outputs = (outputs ?? []).ToList(),
        Root = root,
    };
}
