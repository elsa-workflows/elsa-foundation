using Elsa.Activities.Design.Tests.Fixtures;
using Elsa.Activities.Runtime.Tasks;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>
/// The types that an installed activity takes and returns resolve to their CLR types from the aliases in the catalog, and
/// not to <c>object</c>.
/// </summary>
public sealed class ActivityIoTypeRegistrationTests
{
    [Fact]
    public async Task The_aliases_in_the_catalog_resolve_to_the_types_an_installed_activity_takes()
    {
        await using var catalog = RegisteredCatalog.Create(services => services.AddActivity<ComplexInputsActivity>());
        var inputs = Assert.Single(await catalog.Source.Read(CancellationToken.None)).Inputs.ToDictionary(input => input.ReferenceKey);
        var registry = await RegisterAsync<ComplexInputsActivity>();

        foreach (var (key, type) in new[] { ("Payload", typeof(FixturePayload)), ("Mode", typeof(FixtureMode)), ("Label", typeof(string)) })
        {
            var stored = inputs[key].Type;
            Assert.DoesNotContain(", Version=", stored.Alias, StringComparison.Ordinal);
            Assert.Equal(type, TypeReferenceFactory.Resolve(stored, alias => registry.TryGetTypeOrDefault(alias, out var found) ? found : typeof(object)));
        }
    }

    [Fact]
    public async Task A_stored_generic_input_alias_from_before_the_package_rename_resolves_to_its_declared_type()
    {
        var type = typeof(Tuple<ConnectionReference[], int>);
        var storedAlias = type.FullName!.Replace(", Elsa.Activities.Core,", ", Elsa.Activities.Contracts,", StringComparison.Ordinal);
        await using var catalog = RegisteredCatalog.Create(services => services.AddActivity<GenericInputActivity>());
        var input = Assert.Single(Assert.Single(await catalog.Source.Read(CancellationToken.None)).Inputs);
        var registry = await RegisterAsync<GenericInputActivity>();

        Assert.Equal(storedAlias, input.Type.Alias);
        Assert.Equal(type, registry.GetTypeOrDefault(storedAlias));
    }

    [Fact]
    public async Task Element_nullable_result_and_output_types_are_registered_and_a_second_pass_changes_nothing()
    {
        var registry = await RegisterAsync<RouteParcel>(passes: 2);

        foreach (var type in new[] { typeof(Parcel), typeof(ParcelPriority), typeof(ParcelRoute), typeof(Depot), typeof(Crate) })
            Assert.Equal(type, registry.GetTypeOrDefault(TypeAliasConvention.CanonicalAlias(type)));
        Assert.DoesNotContain(typeof(RouteParcel), registry.ListTypes());
    }

    private static async Task<IWellKnownTypeRegistry> RegisterAsync<TActivity>(int passes = 1) where TActivity : class, IActivityImplementation
    {
        var registry = SerializationServices.TypeRegistry();
        registry.RegisterType(typeof(string), "String");
        registry.RegisterType(typeof(System.Text.Json.JsonElement), "Any");
        await using var module = new ServiceCollection().AddActivity<TActivity>().BuildServiceProvider();
        await using var shell = module.CreateAsyncScope();
        var task = new RegisterActivityTypesStartupTask(registry, shell.ServiceProvider.GetRequiredService<IActivityRegistry>(),
            NullLogger<RegisterActivityTypesStartupTask>.Instance);
        for (var pass = 0; pass < passes; pass++)
            await task.ExecuteAsync(CancellationToken.None);
        return registry;
    }

    private sealed record Parcel(string Id);
    private sealed record Crate(string Id);
    private enum ParcelPriority { Normal, Express }
    private sealed record Depot(string Name);
    private sealed record ParcelRoute([property: Output] IReadOnlyList<Depot> Stops);

    [Activity("Tests.GenericInput"), Version("1.0.0")]
    private sealed class GenericInputActivity : Activity<int>
    {
        [ActivityInput] public Tuple<ConnectionReference[], int>? Value { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            throw new NotSupportedException();
    }

    [Activity("Tests.RouteParcel"), Version("1.0.0")]
    private sealed class RouteParcel : Activity<ParcelRoute>
    {
        [ActivityInput] public IReadOnlyList<Parcel> Parcels { get; set; } = [];
        [ActivityInput] public List<List<Crate>> Crates { get; set; } = [];
        [ActivityInput] public ParcelPriority? Priority { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            throw new NotSupportedException();
    }
}
