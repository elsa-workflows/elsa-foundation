using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Json;
using CShells;
using CShells.Configuration;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Modularity.Core.Exceptions;
using Elsa.Modularity.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Elsa.Persistence.Schema;
using Elsa.Testing;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Elsa.Modularity.EntityFrameworkCore.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UpgradedModuleCollection
{
    /// <summary>
    /// Two loaded generations of one EF module make every discovery over the whole process refuse, so these tests run
    /// alone, after every test that discovers modules that way.
    /// </summary>
    public const string Name = "Upgraded EF module generations";
}

/// <summary>
/// Superseded package generations, as the activation guard reads them: a module upgraded in place leaves its previous
/// generation loaded in a load context Nuplane never unloads, so reading every load context finds the module declared
/// twice and the catalog refuses every apply until the host restarts. The guard judges the shell generation an apply is
/// about to build, which composes the active package set, so a replaced generation stops counting for it at once.
/// </summary>
[Collection(UpgradedModuleCollection.Name)]
public sealed class LoadedEfModuleAssemblySourceTests : IDisposable
{
    private readonly string _module = $"Upgraded{Guid.NewGuid():N}";
    private readonly List<AssemblyLoadContext> _contexts = [];
    private readonly Assembly _previous;
    private readonly Assembly _current;

    public LoadedEfModuleAssemblySourceTests()
    {
        var image = Image(_module);
        _previous = Load(image);
        _current = Load(image);
    }

    [Fact]
    public async Task A_replaced_generation_of_a_module_is_not_read_so_the_module_is_declared_once()
    {
        var loaded = await new LoadedEfModuleAssemblySource(new Replaced(_previous)).GetAssembliesAsync();

        Assert.DoesNotContain(_previous, loaded);
        Assert.Same(_current, Assert.Single(EfModuleCatalog.Discover(Generations(loaded))).Assembly);
    }

    /// <summary>What the exclusion prevents: with no evidence of a replacement both generations are read, and refused.</summary>
    [Fact]
    public async Task Without_a_superseded_source_both_generations_are_read_and_the_catalog_refuses_them()
    {
        var loaded = await new LoadedEfModuleAssemblySource().GetAssembliesAsync();

        Assert.Equal([_previous, _current], Generations(loaded));
        var refusal = Assert.Throws<InvalidOperationException>(() => EfModuleCatalog.Discover(Generations(loaded)));
        Assert.Contains($"'{_module}'", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The shell settings preparer reads the same generations, so the shell reload that follows an in-place upgrade is not
    /// refused for a module declared twice (it was, as <c>configuration-invalid</c>, until the process restarted).
    /// </summary>
    [Fact]
    public async Task The_shell_settings_preparer_reads_only_the_current_generation_so_a_reload_after_an_upgrade_prepares()
    {
        const string feature = "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence";
        _ = typeof(RuntimeDbContext).Assembly;
        var replaced = Load(Image("Workflows.Runtime"));
        var context = new ShellSettingsPreparationContext(new ShellId("default"),
            new Dictionary<string, string?>(), [feature], [], [],
            [new ShellFeaturePreparationDescriptor(feature, [], typeof(RuntimeArtifactsEntityFrameworkCoreFeature), false)],
            [feature], [], []);

        var unaware = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new EfPersistenceShellSettingsPreparer(EmptyConfiguration).PrepareAsync(context));
        Assert.Contains("configuration-invalid", unaware.Message, StringComparison.Ordinal);

        var patch = await new EfPersistenceShellSettingsPreparer(EmptyConfiguration, new Replaced(replaced)).PrepareAsync(context);

        Assert.Empty(patch.ConfigurationData);
    }

    /// <summary>The feature editor's preparer reads the same generations, so it still accepts changes after an in-place upgrade.</summary>
    [Fact]
    public async Task The_feature_editor_reads_only_the_current_generation_so_an_apply_after_an_upgrade_is_accepted()
    {
        const string feature = "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence";
        _ = typeof(RuntimeDbContext).Assembly;
        var replaced = Load(Image("Workflows.Runtime"));
        var catalog = new FakeRuntimeFeatureCatalog(
            new ShellFeatureDescriptor(feature) { StartupType = typeof(RuntimeArtifactsEntityFrameworkCoreFeature) });
        var settings = JsonSerializer.SerializeToElement(new { });
        var context = new FeatureActivationContext(
            new ShellFeatureConfigurationSnapshot("default", "revision", new Dictionary<string, JsonElement>(), settings),
            new FeatureApplyRequest("revision", [new FeatureApplyItem(feature, true, settings)]));

        await Assert.ThrowsAsync<FeatureActivationRefusedException>(() =>
            new EfPersistenceActivationContextPreparer(EmptyConfiguration, catalog, new NoShellDefaults()).PrepareAsync(context));

        Assert.Same(context, await new EfPersistenceActivationContextPreparer(
            EmptyConfiguration, catalog, new NoShellDefaults(), new Replaced(replaced)).PrepareAsync(context));
    }

    private static readonly IConfiguration EmptyConfiguration = new ConfigurationBuilder().Build();

    public void Dispose() => _contexts.ForEach(context => context.Unload());

    /// <summary>
    /// This test's two generations among <paramref name="loaded"/>, oldest first: another test's, still loaded until the
    /// collector reclaims them, would be a collision of their own.
    /// </summary>
    private Assembly[] Generations(IEnumerable<Assembly> loaded) =>
        [.. loaded.Where(assembly => assembly.GetName().Name == _module).OrderBy(assembly => assembly == _current)];

    private Assembly Load(byte[] image)
    {
        var context = new AssemblyLoadContext($"upgraded-module-{Guid.NewGuid():N}", isCollectible: true);
        _contexts.Add(context);
        using var stream = new MemoryStream(image);
        return context.LoadFromStream(stream);
    }

    /// <summary>An assembly that declares one EF module and nothing else.</summary>
    private static byte[] Image(string module)
    {
        var declaration = new CustomAttributeBuilder(
            typeof(EfModuleAttribute).GetConstructor([typeof(string), typeof(Type)])!,
            [module, typeof(object)],
            [typeof(EfModuleAttribute).GetProperty(nameof(EfModuleAttribute.HistoryModule))!],
            [module]);
        var builder = new PersistedAssemblyBuilder(new AssemblyName(module), typeof(object).Assembly, [declaration]);
        builder.DefineDynamicModule(module);
        using var image = new MemoryStream();
        builder.Save(image);
        return image.ToArray();
    }

    private sealed class NoShellDefaults : IEfToolingShellDefaults
    {
        public void Configure(ShellBuilder builder, IConfiguration configuration) { }
    }

    /// <summary>A host whose package runtime replaced exactly <paramref name="assembly"/>.</summary>
    private sealed class Replaced(Assembly assembly) : ISupersededAssemblySource
    {
        public ValueTask<IReadOnlySet<Assembly>> GetReplacedAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlySet<Assembly>>(new HashSet<Assembly> { assembly });

        public ValueTask<IReadOnlySet<Assembly>> GetRetiredAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlySet<Assembly>>(new HashSet<Assembly>());
    }
}
