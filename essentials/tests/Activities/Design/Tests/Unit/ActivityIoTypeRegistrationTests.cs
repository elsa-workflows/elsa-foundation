using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using CShells.Features;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Tests.ClrFixture;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Tasks;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;


namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>
/// The proof that an activity's input types resolve to their real CLR types: an activity with a complex-typed AND an enum-typed input,
/// run through the reflection-only scanner → the runtime registration startup pass → the compiler's resolution
/// logic, resolves each input back to its REAL CLR type — NOT <c>object</c> — with the stored token being an
/// alias only (never an assembly-qualified name). Also covers the dynamically-loaded package path:
/// activities surfaced by an <see cref="IFeatureAssemblyProvider"/> (and NOT the host AppDomain) register too.
/// </summary>
public sealed class ActivityIoTypeRegistrationTests
{
    private static readonly IServiceProvider EmptyServiceProvider = new ServiceCollection().BuildServiceProvider();

    private static ClrAssemblyScanner CreateScanner() =>
        new(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(), NullLogger<ClrAssemblyScanner>.Instance);

    // Builds the startup task. With no baseAssemblies override the public (DI) constructor is used, which scans
    // the host AppDomain; supply baseAssemblies to substitute the runtime-loaded source (e.g. exclude it) so the
    // IFeatureAssemblyProvider path can be exercised in isolation.
    private static RegisterActivityTypesStartupTask CreateTask(
        IWellKnownTypeRegistry registry,
        IEnumerable<IFeatureAssemblyProvider>? providers = null,
        Func<IEnumerable<Assembly>>? baseAssemblies = null,
        IServiceProvider? shellServices = null) =>
        baseAssemblies is null
            ? new(registry, providers ?? [], shellServices ?? EmptyServiceProvider, NullLogger<RegisterActivityTypesStartupTask>.Instance)
            : new(registry, providers ?? [], shellServices ?? EmptyServiceProvider, NullLogger<RegisterActivityTypesStartupTask>.Instance, baseAssemblies);

    // Mirrors WorkflowExecutableCompiler.ResolveInputType: close the authored (alias, kind) into a CLR type via
    // the registry, unknown alias → object.
    private static Type Resolve(IWellKnownTypeRegistry registry, TypeReference reference) =>
        TypeReferenceFactory.Resolve(reference, alias => registry.TryGetTypeOrDefault(alias, out var type) ? type : typeof(object));

    [Fact]
    public async Task ComplexAndEnumInputs_ResolveToRealClrType_AfterScanAndRegistration()
    {
        // 1. Scan the application output folder (where the runtime-loaded ClrFixture assembly lives) the same
        //    way the CLR reconciliation source does. The scanner emits alias-only TypeReferences.
        var models = CreateScanner().Scan(AppContext.BaseDirectory);
        var activity = Assert.Single(models, m => m.ActivityTypeKey == typeof(ComplexInputFixtureActivity).FullName);
        var inputsByName = activity.Inputs.ToDictionary(i => i.Name, StringComparer.Ordinal);

        var payloadRef = inputsByName["Payload"].Type;
        var modeRef = inputsByName["Mode"].Type;
        var labelRef = inputsByName["Label"].Type;

        // The stored token is the canonical alias: dotted FullName for the complex/enum types, bare for the primitive.
        Assert.Equal(typeof(FixturePayload).FullName, payloadRef.Alias);
        Assert.Equal(typeof(FixtureMode).FullName, modeRef.Alias);
        Assert.Equal("String", labelRef.Alias);

        // No assembly-qualified-name substring anywhere in the stored tokens (no assembly/version leakage).
        foreach (var alias in new[] { payloadRef.Alias, modeRef.Alias, labelRef.Alias })
            Assert.DoesNotContain(", Version=", alias, StringComparison.Ordinal);

        // 2. Run the runtime registration pass over a fresh registry. It reflects the runtime-loaded activity
        //    types (the ClrFixture assembly is loaded in this test process) and registers each I/O element type
        //    under the SAME convention the scanner used.
        var registry = SeedPrimitives(SerializationServices.TypeRegistry());
        await CreateTask(registry).ExecuteAsync(CancellationToken.None);

        // 3. The compiler's resolution now yields the REAL CLR types, not object.
        Assert.Equal(typeof(FixturePayload), Resolve(registry, payloadRef));
        Assert.Equal(typeof(FixtureMode), Resolve(registry, modeRef));
        Assert.Equal(typeof(string), Resolve(registry, labelRef));

        // Regression guard: the enum/complex inputs must not silently degrade to object.
        Assert.NotEqual(typeof(object), Resolve(registry, payloadRef));
        Assert.NotEqual(typeof(object), Resolve(registry, modeRef));
    }

    [Fact]
    public void NestedNonActivityMetadata_DoesNotEnterActivityCatalog()
    {
        var models = CreateScanner().Scan(AppContext.BaseDirectory);

        Assert.Contains(models, model => model.ActivityTypeKey == typeof(ComplexInputFixtureActivity).FullName);
        Assert.DoesNotContain(models, model => model.ActivityTypeKey == typeof(NonActivityFixtureHost.NestedMetadata).FullName);
    }

    [Fact]
    public async Task NestedNonActivityMetadata_DoesNotEnterActivityTypeRegistry()
    {
        var registry = SeedPrimitives(SerializationServices.TypeRegistry());
        await CreateTask(
            registry,
            baseAssemblies: () => [typeof(ComplexInputFixtureActivity).Assembly])
            .ExecuteAsync(CancellationToken.None);

        var registeredTypes = registry.ListTypes().ToArray();
        Assert.Contains(typeof(ComplexInputFixtureActivity), registeredTypes);
        Assert.DoesNotContain(typeof(NonActivityFixtureHost.NestedMetadata), registeredTypes);
        Assert.DoesNotContain(typeof(NonActivityFixtureHost.MetadataPayload), registeredTypes);
    }

    [Fact]
    public async Task RegisteredActivity_TypesItTakesAndReturns_ResolveToRealClrType()
    {
        await using var module = new ServiceCollection().AddActivity<RouteParcel>().BuildServiceProvider();
        await using var shell = module.CreateAsyncScope();
        var registry = SeedPrimitives(SerializationServices.TypeRegistry());
        await CreateTask(registry, baseAssemblies: () => [], shellServices: shell.ServiceProvider).ExecuteAsync(CancellationToken.None);

        foreach (var type in new[] { typeof(Parcel), typeof(ParcelPriority), typeof(ParcelRoute), typeof(Depot), typeof(Crate) })
            Assert.Equal(type, registry.GetTypeOrDefault(TypeAliasConvention.CanonicalAlias(type)));
    }

    private sealed record Parcel(string Id);
    private sealed record Crate(string Id);
    private enum ParcelPriority { Normal, Express }
    private sealed record Depot(string Name);
    private sealed record ParcelRoute([property: Output] IReadOnlyList<Depot> Stops);

    [Activity("Tests.RouteParcel"), Version("1.0.0")]
    private sealed class RouteParcel : Activity<ParcelRoute>
    {
        [ActivityInput] public IReadOnlyList<Parcel> Parcels { get; set; } = [];
        [ActivityInput] public List<List<Crate>> Crates { get; set; } = [];
        [ActivityInput] public ParcelPriority? Priority { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task RegistrationPass_IsIdempotent()
    {
        var registry = SeedPrimitives(SerializationServices.TypeRegistry());
        var task = CreateTask(registry);

        await task.ExecuteAsync(CancellationToken.None);
        await task.ExecuteAsync(CancellationToken.None); // Must not throw on the fail-fast duplicate rule.

        Assert.True(registry.TryGetType(typeof(FixturePayload).FullName!, out var resolved));
        Assert.Equal(typeof(FixturePayload), resolved);
    }

    [Fact]
    public async Task DynamicallyLoadedActivityIoTypes_RegisteredViaFeatureAssemblyProvider()
    {
        // Exclude the host AppDomain (baseAssemblies → empty) so the ONLY source is the provider-supplied
        // assembly — i.e. the dynamically-loaded package activity path, not the framework scan.
        var registry = SeedPrimitives(SerializationServices.TypeRegistry());
        var provider = new StubFeatureAssemblyProvider(typeof(ComplexInputFixtureActivity).Assembly);
        var task = CreateTask(registry, providers: [provider], baseAssemblies: static () => []);

        await task.ExecuteAsync(CancellationToken.None);
        await task.ExecuteAsync(CancellationToken.None); // Idempotent across the provider path too.

        Assert.True(registry.TryGetType(typeof(FixturePayload).FullName!, out var payload));
        Assert.Equal(typeof(FixturePayload), payload);
        Assert.True(registry.TryGetType(typeof(FixtureMode).FullName!, out var mode));
        Assert.Equal(typeof(FixtureMode), mode);
    }

    // A package upgraded in place leaves its previous release loaded, so the AppDomain holds a second assembly that declares
    // the same activity type, and the same alias, and it may well be enumerated first. Registering it made the new shell
    // construct the previous release's class: it ignored the inputs the new release added, or failed to construct because
    // its services are registered under the new release's types.
    [Fact]
    public Task ShellFeatureAssembly_WinsOverAPreviousReleaseStillLoadedInTheAppDomain() =>
        WithPreviousRelease(async (current, previous) =>
        {
            var registry = SeedPrimitives(SerializationServices.TypeRegistry());

            await CreateTask(registry, baseAssemblies: () => [previous, current], shellServices: ShellComposing(current)).ExecuteAsync(CancellationToken.None);

            AssertCurrentReleaseRegistered(registry);
        });

    [Fact]
    public Task ProviderAssembly_WinsOverAPreviousReleaseStillLoadedInTheAppDomain() =>
        WithPreviousRelease(async (current, previous) =>
        {
            var registry = SeedPrimitives(SerializationServices.TypeRegistry());

            await CreateTask(registry, providers: [new StubFeatureAssemblyProvider(current)], baseAssemblies: () => [previous, current])
                .ExecuteAsync(CancellationToken.None);

            AssertCurrentReleaseRegistered(registry);
        });

    // The order alone keeps a previous release from claiming an alias the current release declares too. Only the exclusion
    // keeps it from claiming one the current release no longer declares, such as an activity the upgrade removed: nothing
    // registered first stands in its way. The previous release here declares exactly such an activity.
    [Fact]
    public Task PreviousReleaseOfAShellFeatureAssembly_ClaimsNoAlias_NotEvenOneTheCurrentReleaseNoLongerDeclares() =>
        WithPreviousRelease(async (current, previous) =>
        {
            var registry = SeedPrimitives(SerializationServices.TypeRegistry());

            await CreateTask(registry, baseAssemblies: () => [previous, current], shellServices: ShellComposing(current)).ExecuteAsync(CancellationToken.None);

            Assert.False(registry.TryGetType(RemovedActivityName, out _));
            AssertCurrentReleaseRegistered(registry);
        }, PreviousReleaseDeclaringARemovedActivity);

    // The other direction: with no shell feature naming the package, the same assembly is scanned like any other loaded one,
    // so the activity above is registrable and the previous test fails without the exclusion.
    [Fact]
    public Task PreviousRelease_IsScannedLikeAnyLoadedAssembly_WhenNoShellFeatureNamesItsPackage() =>
        WithPreviousRelease(async (current, previous) =>
        {
            var registry = SeedPrimitives(SerializationServices.TypeRegistry());

            await CreateTask(registry, baseAssemblies: () => [previous, current]).ExecuteAsync(CancellationToken.None);

            Assert.True(registry.TryGetType(RemovedActivityName, out var removed));
            Assert.Same(previous, removed.Assembly);
        }, PreviousReleaseDeclaringARemovedActivity);

    private const string RemovedActivityName = "Elsa.Activities.Design.Tests.ClrFixture.RemovedFixtureActivity";

    /// <summary>A shell composed of one feature whose class lives in <paramref name="release"/>, as the shell's descriptors name it.</summary>
    private static ServiceProvider ShellComposing(Assembly release) => new ServiceCollection()
        .AddSingleton<IReadOnlyCollection<ShellFeatureDescriptor>>([new ShellFeatureDescriptor("Fixture") { StartupType = release.GetType(typeof(ComplexInputFixtureActivity).FullName!, throwOnError: true) }])
        .BuildServiceProvider();

    /// <summary>
    /// Runs <paramref name="test"/> with the fixture assembly as the current release and, as the previous one, what
    /// <paramref name="loadPrevious"/> loads into a collectible context of its own: by default a second copy of the same file.
    /// </summary>
    private static async Task WithPreviousRelease(Func<Assembly, Assembly, Task> test, Func<AssemblyLoadContext, Assembly>? loadPrevious = null)
    {
        var current = typeof(ComplexInputFixtureActivity).Assembly;
        var previousContext = new AssemblyLoadContext("previous-release", isCollectible: true);
        try
        {
            await test(current, (loadPrevious ?? (context => context.LoadFromAssemblyPath(current.Location)))(previousContext));
        }
        finally
        {
            previousContext.Unload();
        }
    }

    /// <summary>
    /// An assembly named like the fixture assembly that declares one activity, <see cref="RemovedActivityName"/>, which the
    /// fixture assembly does not: a previous release that had an activity the current one removed. It is loaded from an image,
    /// not built in memory, because the registration pass skips dynamic assemblies.
    /// </summary>
    private static Assembly PreviousReleaseDeclaringARemovedActivity(AssemblyLoadContext context)
    {
        var name = typeof(ComplexInputFixtureActivity).Assembly.GetName().Name!;
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var activity = builder.DefineDynamicModule(name)
            .DefineType(RemovedActivityName, TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [typeof(Runtime.Core.Contracts.IActivity)]);
        activity.DefineDefaultConstructor(MethodAttributes.Public);
        var contract = typeof(Runtime.Core.Contracts.IActivity).GetMethod(nameof(Runtime.Core.Contracts.IActivity.ExecuteAsync))!;
        var execute = activity.DefineMethod(
            contract.Name,
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
            contract.ReturnType,
            [.. contract.GetParameters().Select(parameter => parameter.ParameterType)]);
        var body = execute.GetILGenerator();
        body.Emit(OpCodes.Newobj, typeof(NotSupportedException).GetConstructor(Type.EmptyTypes)!);
        body.Emit(OpCodes.Throw);
        activity.DefineMethodOverride(execute, contract);
        activity.CreateType();

        using var image = new MemoryStream();
        builder.Save(image);
        image.Position = 0;
        return context.LoadFromStream(image);
    }

    private static void AssertCurrentReleaseRegistered(IWellKnownTypeRegistry registry)
    {
        Assert.True(registry.TryGetType(TypeAliasConvention.CanonicalAlias(typeof(ComplexInputFixtureActivity)), out var activity));
        Assert.Same(typeof(ComplexInputFixtureActivity), activity);
        Assert.True(registry.TryGetType(typeof(FixturePayload).FullName!, out var payload));
        Assert.Same(typeof(FixturePayload), payload);
    }

    [Fact]
    public async Task FaultingFeatureAssemblyProvider_IsTolerated_AndDoesNotAbortRegistration()
    {
        var registry = SeedPrimitives(SerializationServices.TypeRegistry());
        var providers = new IFeatureAssemblyProvider[]
        {
            new ThrowingFeatureAssemblyProvider(),
            new StubFeatureAssemblyProvider(typeof(ComplexInputFixtureActivity).Assembly)
        };

        // A misbehaving provider must not abort the pass; the well-behaved provider's types still register.
        await CreateTask(registry, providers, baseAssemblies: static () => []).ExecuteAsync(CancellationToken.None);

        Assert.True(registry.TryGetType(typeof(FixturePayload).FullName!, out var payload));
        Assert.Equal(typeof(FixturePayload), payload);
    }

    private static IWellKnownTypeRegistry SeedPrimitives(IWellKnownTypeRegistry registry)
    {
        registry.RegisterType(typeof(string), "String");
        registry.RegisterType(typeof(System.Text.Json.JsonElement), "Any");
        return registry;
    }

    private sealed class StubFeatureAssemblyProvider(params Assembly[] assemblies) : IFeatureAssemblyProvider
    {
        public Task<IEnumerable<Assembly>> GetAssembliesAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken = default) =>
            Task.FromResult<IEnumerable<Assembly>>(assemblies);
    }

    private sealed class ThrowingFeatureAssemblyProvider : IFeatureAssemblyProvider
    {
        public Task<IEnumerable<Assembly>> GetAssembliesAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Provider failed to enumerate assemblies.");
    }
}
