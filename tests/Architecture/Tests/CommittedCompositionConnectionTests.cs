using System.Reflection;
using CShells.Configuration;
using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.ResourceResolution;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Xunit;
using YamlDotNet.RepresentationModel;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// A committed composition names one provider, or none, and almost never names a connection, so every
/// entry lands on <see cref="EfConnectionDefaults.ResolveConnectionString"/>'s fallbacks. That is only safe
/// while the composition and the modules agree on what those fallbacks are, and they can disagree two ways:
/// a module whose default connection name is not the shared <c>Elsa</c> finds nothing when a stack supplies
/// only the shared entry, and a feature left on the default Sqlite provider picks up the shared entry even
/// when it holds another engine's connection string. Both fail at shell activation rather than at review, so
/// these guards resolve every EF feature the committed Workbench compositions compose — the two compose
/// stacks, <c>shells.json</c> and <c>shells.baseline.json</c> — through the real resolver.
/// </summary>
/// <remarks>
/// The catalog these guards resolve against is read from the compiled feature types and their
/// <see cref="UsesEfModuleAttribute"/> / <see cref="EfModuleAttribute"/> declarations, so a renamed feature, a
/// changed default provider or a changed <see cref="EfModuleAttribute.DefaultConnectionName"/> reaches the
/// resolution checks as it would reach a host. A feature the catalog cannot see would be skipped in silence;
/// <see cref="Every_entity_framework_feature_a_committed_composition_composes_is_in_the_catalog"/> makes that
/// loud, and it is derived from the compositions rather than from a list.
/// </remarks>
public sealed class CommittedCompositionConnectionTests
{
    /// <summary>
    /// Every EF feature that resolves a connection of its own, by feature name: the provider it selects when a
    /// composition names none, and the connection name it falls back to when a composition names no connection.
    /// </summary>
    private static IReadOnlyDictionary<string, EfFeature> EfFeatures => Catalog.Value;

    private static readonly Lazy<IReadOnlyDictionary<string, EfFeature>> Catalog = new(BuildCatalog);

    private sealed record EfFeature(Type Type, string Provider, string ConnectionName);

    private static IReadOnlyDictionary<string, EfFeature> BuildCatalog()
    {
        var modules = RuntimeLibraries.Assemblies
            .SelectMany(assembly => assembly.GetCustomAttributes<EfModuleAttribute>())
            .ToDictionary(module => module.Name, StringComparer.Ordinal);

        // A feature that carries both a provider and a connection name resolves its own connection; the rest either
        // compose onto a context another feature bound, or pin one engine and take a connection string only.
        return RuntimeLibraries.FeatureTypes
            .Where(type => IsStringSetting(type, "Provider") && IsStringSetting(type, "ConnectionName"))
            .Where(type => type.GetConstructor(Type.EmptyTypes) is not null)
            .ToDictionary(
                ShellBuilder.ResolveFeatureName,
                type => new EfFeature(type, DefaultProvider(type), DefaultConnectionName(type, modules)),
                StringComparer.Ordinal);
    }

    private static bool IsStringSetting(Type type, string name) =>
        type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { PropertyType: var propertyType, CanWrite: true } &&
        propertyType == typeof(string);

    /// <summary>The provider a fresh feature carries, or <c>Sqlite</c>, which every feature reads an unset value as.</summary>
    private static string DefaultProvider(Type feature) =>
        feature.GetProperty("Provider")!.GetValue(Activator.CreateInstance(feature)) is string { Length: > 0 } provider ? provider : "Sqlite";

    /// <summary>
    /// The connection name a feature falls back to: its EF module's <see cref="EfModuleAttribute.DefaultConnectionName"/>,
    /// else a <c>DefaultConnectionName</c> constant of its own, else <see cref="EfConnectionDefaults.ConnectionName"/>.
    /// A module name that matches no declaration, or two modules that disagree, fail the catalog rather than guess.
    /// </summary>
    private static string DefaultConnectionName(Type feature, IReadOnlyDictionary<string, EfModuleAttribute> modules)
    {
        var used = feature.GetCustomAttributes<UsesEfModuleAttribute>().Select(uses => uses.Module).ToArray();
        var unknown = used.Where(module => !modules.ContainsKey(module)).ToArray();
        Assert.True(unknown.Length == 0, $"{feature.FullName} uses EF module(s) no runtime library declares: {string.Join(", ", unknown)}.");

        var names = used.Select(module => modules[module].DefaultConnectionName).Distinct(StringComparer.Ordinal).ToArray();
        Assert.True(names.Length <= 1, $"{feature.FullName} uses EF modules with different default connection names: {string.Join(", ", names)}.");

        return names.SingleOrDefault()
               ?? feature.GetField("DefaultConnectionName", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() as string
               ?? EfConnectionDefaults.ConnectionName;
    }

    /// <summary>
    /// The EF-named features that deliberately resolve no connection of their own, so a composition may list
    /// them without naming a provider. Each composes onto a context another feature in the same composition
    /// already bound, which is why <see cref="EfFeatures"/> does not carry them.
    /// </summary>
    private static readonly HashSet<string> ContextSharingFeatures = new(StringComparer.Ordinal)
    {
        "WorkflowsDashboardPortfolioEntityFrameworkCore",
        "WorkflowsRuntimePublicationEntityFrameworkCorePersistence"
    };

    // The compose stacks run in Production, where shells.Production.json sits above the composition the stack
    // mounts and adds features of its own. WorkbenchConfigurationTests layers the same shell files and
    // environment; this adds appsettings.json underneath them, because connection resolution reads it and that
    // class does not care about connections.
    [Theory]
    [InlineData("docker-compose.yml", "docker/compose/elsa-workbench.shells.json")]
    [InlineData("docker-compose.images.yml", "hosts/src/Elsa.Workbench.Host/shells.json")]
    public void Every_ef_feature_a_production_compose_stack_composes_resolves_a_connection(string composeFile, string shellsJson) =>
        AssertEveryEfFeatureResolves(ComposeStack(composeFile, shellsJson), $"{composeFile} over {shellsJson}");

    // The compositions a host runs directly, with no overlay and no environment.
    [Theory]
    [InlineData("hosts/src/Elsa.Workbench.Host/shells.json")]
    [InlineData("hosts/src/Elsa.Workbench.Host/shells.baseline.json")]
    public void Every_ef_feature_a_committed_shell_composition_composes_resolves_a_connection(string shellsJson) =>
        AssertEveryEfFeatureResolves(
            WorkbenchConfiguration().AddJsonFile(Path.Join(RepoRoot, shellsJson)).Build(),
            shellsJson);

    /// <summary>
    /// The shells a host ships with run on a database server once the host names one: no feature keeps SQLite without a file of
    /// its own, and none is given the server's provider with a SQLite file.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShippedShells))]
    public void Every_ef_feature_of_a_shipped_shell_follows_a_host_on_a_database_server(string shellsJson) =>
        AssertEveryEfFeatureResolves(
            WorkbenchConfiguration().AddJsonFile(Path.Join(RepoRoot, shellsJson)).AddInMemoryCollection(new Dictionary<string, string?>
            {
                [EfHostProvider.ConfigurationKey] = "PostgreSql",
                ["ConnectionStrings:Elsa"] = "Host=db;Database=elsa"
            }).Build(),
            shellsJson);

    /// <summary>The workflow engine keeps its own provider, so a host can keep it in a database of its own.</summary>
    [Fact]
    public void The_workflow_engine_does_not_follow_the_host()
    {
        var engine = EfProviderAgreement.Discover(RuntimeLibraries.Assemblies).Where(usage => usage.Modules.Contains("Engine")).ToArray();

        Assert.NotEmpty(engine);
        Assert.All(engine, usage => Assert.False(usage.FollowsHostProvider));
    }

    /// <summary>
    /// These two are the Sqlite compositions, and <c>appsettings.json</c> underneath them supplies a Sqlite
    /// <c>ConnectionStrings:Elsa</c>. Resolution alone therefore cannot fail here: a feature switched to
    /// PostgreSql would quietly resolve <c>Data Source=elsa.db</c> and only die inside the provider at
    /// activation. Guard the property the files actually hold instead of inferring it from a resolution that
    /// no longer throws.
    /// </summary>
    [Theory]
    [InlineData("hosts/src/Elsa.Workbench.Host/shells.json")]
    [InlineData("hosts/src/Elsa.Workbench.Host/shells.baseline.json")]
    public void Every_ef_feature_a_committed_shell_composition_composes_selects_sqlite(string shellsJson)
    {
        var configuration = WorkbenchConfiguration().AddJsonFile(Path.Join(RepoRoot, shellsJson)).Build();
        var failures = Features(configuration)
            .Where(entry => EfFeatures.ContainsKey(entry.Key))
            .Select(entry => (entry.Key, Provider: ProviderFor(entry)))
            .Where(entry => EfRelationalProviderBinding.Normalize(entry.Provider) != "sqlite")
            .Select(entry => $"  {entry.Key} selects {entry.Provider}.")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            failures.Length == 0,
            $"{shellsJson} is a Sqlite composition, and the connection it falls back to is a Sqlite file. " +
            "A feature that selects another provider here needs a connection of that engine named on it, and a " +
            "guard that checks the pair — see the compose stacks:" +
            Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// Every guard here filters composition entries through <see cref="EfFeatures"/>, so a feature the catalog
    /// cannot see is skipped rather than checked. This makes that silence loud: an EF-named entry must either
    /// resolve its own connection or be a known context-sharing feature.
    /// </summary>
    [Fact]
    public void Every_entity_framework_feature_a_committed_composition_composes_is_in_the_catalog()
    {
        var unknown = Compositions()
            .SelectMany(composition => Features(composition.Configuration).Select(entry => (composition.Name, entry.Key)))
            .Where(entry => entry.Key.Contains("EntityFrameworkCore", StringComparison.Ordinal)
                && !EfFeatures.ContainsKey(entry.Key)
                && !ContextSharingFeatures.Contains(entry.Key))
            .Select(entry => $"  {entry.Key} (composed by {entry.Name})")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            unknown.Length == 0,
            "These composed EF features resolve no connection here, because the catalog did not find them. Either the " +
            "feature lacks public string Provider/ConnectionName settings or a parameterless constructor, its library is not " +
            "referenced by this project, or it composes onto another feature's context, in which case add it to ContextSharingFeatures:" +
            Environment.NewLine + string.Join(Environment.NewLine, unknown));
    }

    /// <summary>The shells a host or an image ships with.</summary>
    public static TheoryData<string> ShippedShells =>
    [
        "hosts/src/Elsa.Workbench.Host/shells.json",
        "hosts/src/Elsa.Workbench.Host/shells.baseline.json",
        "hosts/src/Elsa.Foundation.Host/shells.json",
        "docker/profiles/essentials/shells.json"
    ];

    private static IConfiguration ComposeStack(string composeFile, string shellsJson) =>
        WorkbenchConfiguration()
            .AddJsonFile(Path.Join(RepoRoot, shellsJson))
            .AddJsonFile(Path.Join(RepoRoot, "hosts/src", "Elsa.Workbench.Host", "shells.Production.json"))
            .AddJsonFile(Path.Join(RepoRoot, "hosts/src", "Elsa.Workbench.Host", "shells.Engine.Production.json"))
            .AddInMemoryCollection(ReadWorkbenchEnvironment(Path.Join(RepoRoot, "docker", "compose", composeFile))
                .Select(entry => KeyValuePair.Create(entry.Key.Replace("__", ":"), (string?)entry.Value)))
            .Build();

    /// <summary>
    /// What the host has already layered before it reaches its shell files: <c>WebApplication.CreateBuilder</c>
    /// reads <c>appsettings.json</c> first, and that file supplies a <c>ConnectionStrings:Elsa</c> of its own.
    /// A guard that skipped it would resolve differently from the host it models — and would go red the day a
    /// deployment moved its connection string out of <c>environment:</c> and into an appsettings file.
    /// </summary>
    private static IConfigurationBuilder WorkbenchConfiguration() =>
        new ConfigurationBuilder().AddJsonFile(Path.Join(RepoRoot, "hosts/src", "Elsa.Workbench.Host", "appsettings.json"));

    private static IEnumerable<(string Name, IConfiguration Configuration)> Compositions()
    {
        yield return ("docker-compose.yml", ComposeStack("docker-compose.yml", "docker/compose/elsa-workbench.shells.json"));
        yield return ("docker-compose.images.yml", ComposeStack("docker-compose.images.yml", "hosts/src/Elsa.Workbench.Host/shells.json"));
        foreach (string shellsJson in ShippedShells)
            yield return (shellsJson, WorkbenchConfiguration().AddJsonFile(Path.Join(RepoRoot, shellsJson)).Build());
    }

    [Fact]
    public void Connection_checks_use_the_winning_shell_settings_before_applying_Elsa_defaults()
    {
        const string feature = "DiagnosticsOpenTelemetryEntityFrameworkCore";
        const string shell = "CShells:Shells:default";
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Join(RepoRoot, "docker/compose/elsa-workbench.shells.json"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{shell}:Values:Engine"] = "PostgreSql",
                [$"{shell}:Values:Store"] = "Telemetry",
                [$"{shell}:Configuration:{feature}:Provider"] = "$value:Overridden",
                [$"{shell}:Features:{feature}:Provider"] = "$value:Engine",
                [$"{shell}:Features:{feature}:ConnectionName"] = "$value:Store"
            }).Build();

        var settings = Features(configuration).Single(entry => entry.Key == feature);
        Assert.Equal("PostgreSql", settings.Provider);
        Assert.Equal("Telemetry", settings.ConnectionName);

        configuration[$"{shell}:Features:{feature}:Provider"] = "$value:Missing";
        var error = Assert.Throws<InvalidOperationException>(() => Features(configuration));
        Assert.Contains($"{feature}:Provider", error.Message);
    }

    private sealed record ConnectionSettings(string Key, string? Provider, string? ConnectionName, string? ConnectionString);

    /// <summary>The features a composition requests, each with the host's provider where it names none, as the host starts them.</summary>
    private static IReadOnlyList<ConnectionSettings> Features(IConfiguration configuration)
    {
        var shell = configuration.GetSection("CShells:Shells:default");
        var inspection = ShellConfigurationInspector.Inspect(new ShellBuilder(shell.Key).FromConfiguration(shell),
            EfFeatures.Keys.Select(name => new ShellFeatureDescriptor(name)), hostConfiguration: configuration);

        // The catalog covers the EF features checked here. Keep every requested name for the coverage guard.
        // A missing reference must fail before the resolver can mistake it for an omitted setting.
        foreach (var diagnostic in inspection.Diagnostics.Where(d => !d.IsConditional && d.Code == "MissingValue"))
            throw new InvalidOperationException($"Missing named value for {diagnostic.Path}.");

        var requested = inspection.RequestedFeatures.ToArray();
        // Use the catalog's assemblies. A process-wide snapshot can keep another test's collectible module alive.
        var prepared = EfPersistencePreparation.Prepare(
            new ShellSettingsPreparationContext(
                new ShellId(shell.Key),
                inspection.BindingPreview.ToDictionary(setting => setting.Key, setting => setting.Value.GetValue(), StringComparer.OrdinalIgnoreCase),
                requested, [], [],
                [.. requested.Where(EfFeatures.ContainsKey).Select(name => new ShellFeaturePreparationDescriptor(name, [], EfFeatures[name].Type, false))],
                requested, [], []),
            configuration,
            hostAssemblies: RuntimeLibraries.Assemblies);
        Assert.Empty(prepared.RefusalCodes);

        return requested.Select(name => new ConnectionSettings(name,
            prepared.Patch.ConfigurationData.GetValueOrDefault($"{name}:Provider") ?? Setting(name, "Provider"),
            Setting(name, "ConnectionName"), Setting(name, "ConnectionString"))).ToArray();

        string? Setting(string name, string key) =>
            inspection.BindingPreview.GetValueOrDefault($"{name}:{key}")?.GetValue();
    }

    private static string ProviderFor(ConnectionSettings entry) =>
        string.IsNullOrWhiteSpace(entry.Provider) ? EfFeatures[entry.Key].Provider : entry.Provider;

    private static void AssertEveryEfFeatureResolves(IConfiguration configuration, string composition)
    {
        var services = new ConfigurationServices(configuration);
        var failures = Features(configuration)
            .Where(entry => EfFeatures.ContainsKey(entry.Key))
            .Select(entry => Failure(services, entry))
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            failures.Length == 0,
            $"{composition} composes EF features it does not supply a usable connection for:" +
            Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static string? Failure(IServiceProvider services, ConnectionSettings entry)
    {
        var provider = ProviderFor(entry);
        var source = string.IsNullOrWhiteSpace(entry.ConnectionString)
            ? $"ConnectionStrings:{(string.IsNullOrWhiteSpace(entry.ConnectionName) ? ConnectionNameFor(entry.Key) : entry.ConnectionName)}"
            : "its ConnectionString";
        try
        {
            // The module's own Sqlite file only stands in when nothing is configured, and which file that is
            // cannot change whether the entry resolves, so the shared default stands in for every module here.
            var resolved = EfConnectionDefaults.ResolveConnectionString(
                services,
                entry.Key,
                provider,
                entry.ConnectionString,
                entry.ConnectionName,
                ConnectionNameFor(entry.Key));

            // Name the keyword Sqlite rejected rather than the connection string itself: these settings are
            // marked Secret, and a committed demo password has no business being echoed into a CI log.
            // Select is what a module itself calls, so an unknown provider is refused here exactly as it would
            // be at activation, rather than quietly failing the "is it Sqlite" comparison Normalize would allow.
            var sqlite = EfRelationalProviderBinding.Select(provider, entry.Key, true, false, false, false);
            if (!sqlite && !string.IsNullOrWhiteSpace(entry.ConnectionString) && SqliteRefusal(entry.ConnectionString) is null)
                return $"  {entry.Key}: selects {provider}, but its ConnectionString is a Sqlite one. Name Sqlite as its Provider.";
            return sqlite && SqliteRefusal(resolved) is { } refusal
                ? $"  {entry.Key}: selects the Sqlite provider, but {source} is not a Sqlite connection — {refusal} " +
                  "Name the provider that connection belongs to, or point the feature at a connection of its own."
                : null;
        }
        // The two a composition can provoke: the resolver refuses a connection it cannot find, and Select
        // refuses a provider name it does not know. Anything else is a defect in this test or in the code it
        // calls, and is left to surface as itself rather than be reported as a bad composition.
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return $"  {entry.Key}: {exception.Message}";
        }
    }

    private static string? SqliteRefusal(string connectionString)
    {
        try
        {
            _ = new SqliteConnectionStringBuilder(connectionString);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return exception.Message;
        }
    }

    private static string ConnectionNameFor(string feature) => EfFeatures[feature].ConnectionName;

    private static Dictionary<string, string> ReadWorkbenchEnvironment(string composePath)
    {
        using var reader = File.OpenText(composePath);
        var yaml = new YamlStream();
        yaml.Load(reader);

        var environment = Assert.IsType<YamlMappingNode>(yaml.Documents[0].RootNode["services"]["elsa-workbench"]["environment"]);
        return environment.Children.ToDictionary(
            entry => Assert.IsType<YamlScalarNode>(entry.Key).Value!,
            entry => Assert.IsType<YamlScalarNode>(entry.Value).Value!);
    }

    /// <summary>The only service <see cref="EfConnectionDefaults.ResolveConnectionString"/> asks for is <see cref="IConfiguration"/>.</summary>
    private sealed class ConfigurationServices(IConfiguration configuration) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IConfiguration) ? configuration : null;
    }
}
