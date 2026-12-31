using Elsa.Modularity.Core.Contracts;
using Elsa.Modularity.Core.Models;
using Elsa.Persistence.Core.PostgreSql;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.SchemaFinalization;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace Elsa.Modularity.EntityFrameworkCore;

/// <summary>
/// Refuses to enable a feature whose EF module's schema is behind, or whose database holds a finalized schema
/// version this host cannot read. It maps a
/// feature to its module(s) through <c>[UsesEfModule]</c>, resolves that module's provider and connection from the
/// feature's own configuration, and — under <c>Elsa:Persistence:EntityFramework:Migrate:Policy=Validate</c> — asks
/// the module's own history table whether anything is outstanding. Under both policies it then reads the finalization
/// record of every schema family the module owns and refuses when a finalized or completion version is outside this
/// host's readable set, exactly as the module's gate would refuse it at Prepare. Under <c>AutoMigrate</c> it opens
/// the database for that record alone, and a record table that does not exist yet has finalized nothing, so it passes.
/// Under both policies it also refuses a feature whose module has a pending contracting migration its schema family is
/// not yet finalized for, since the module's migrator would refuse that batch at Prepare. That is the
/// one thing that reads the history table under <c>AutoMigrate</c>, and only once such a migration's family is found
/// below its version: a module that has no contracting migration, or whose families have reached their versions, is
/// judged as before.
/// </summary>
/// <remarks>
/// <para>
/// Every refusal names the feature and the module and nothing else. The request this guard reads has had
/// its secret settings restored to their real values before validation, so it is holding live connection
/// strings; the one realistic way one reaches an operator is a driver's own exception message
/// echoing it back. The two failure paths that can carry one treat it differently: a database that cannot
/// be reached or read contributes only its exception <em>type</em> to the refusal — that message is
/// dropped outright, not trusted to a redaction pattern — while a connection or schema this build could
/// not resolve contributes its own message, which never holds anything but configuration key names, but is
/// still redacted before it travels, rather than assuming "this one cannot leak". This type writes no
/// log line at all, for the same reason.
/// </para>
/// <para>
/// It checks pending migrations, not post-migration actions. A declared action is audited by
/// <c>EfModuleMigrator</c> under both policies, and auditing one here would mean reading more than
/// the finalization record under <c>AutoMigrate</c>, which this guard must not do. A module that declares
/// actions has <c>post-migrate</c> named in its refusal instead, so the operator is pointed at the whole path
/// rather than only its first step.
/// </para>
/// </remarks>
internal sealed class EfPendingMigrationActivationGuard(IServiceProvider services, IEfModuleAssemblySource assemblies)
    : IFeatureActivationGuard
{
    private const string ProviderSetting = "Provider";
    private const string ConnectionStringSetting = "ConnectionString";
    private const string ConnectionNameSetting = "ConnectionName";
    private const string SchemaSetting = "Schema";

    public async Task<FeatureActivationDecision> EvaluateAsync(
        FeatureActivationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var loaded = await assemblies.GetAssembliesAsync(cancellationToken);
        var usages = EfProviderAgreement.Discover(loaded);
        var enabled = context.EnabledFeatures;
        var mapped = enabled
            .Select(feature => (Feature: feature, Usage: Find(usages, feature.Id)))
            .Where(candidate => candidate.Usage is not null)
            .ToArray();
        if (mapped.Length == 0)
            return FeatureActivationDecision.Allowed;

        var modules = EfModuleCatalog.Discover(loaded);
        var shellConfiguration = BuildShellConfiguration(context.Shell.Configuration);
        var policy = ResolveMigratePolicy(shellConfiguration);
        var hostProvider = EfHostProvider.Read(shellConfiguration) ?? EfHostProvider.Read(HostConfiguration);
        var probed = new Dictionary<string, Probe>(StringComparer.Ordinal);
        var refusals = new List<FeatureActivationRefusal>();

        foreach (var (feature, usage) in mapped)
        foreach (var module in usage!.Modules)
        {
            // A module name nothing loaded declares is not this guard's to judge: the feature's own
            // startup is where an unresolvable dependency surfaces, with the whole shell's composition
            // in view rather than one attribute's string.
            if (EfModuleCatalog.Find(modules, module) is not { } descriptor)
                continue;

            // This guard cannot tell which database such a module uses. The feature's own start applies the policy.
            if (descriptor.ConnectsItself)
                continue;

            foreach (var source in Sources(feature, usage, module, enabled, usages))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var settings = Settings.From(source.Configuration, source.FollowsHostProvider ? hostProvider : null);
                var key = settings.Key(descriptor, policy);
                if (!probed.TryGetValue(key, out var probe))
                {
                    probe = await ProbeAsync(descriptor, settings, policy, cancellationToken);
                    probed[key] = probe;
                }

                if (probe.Verdict is not Verdict.Current)
                    refusals.Add(new(feature.Id, Describe(feature.Id, descriptor, source.Feature, settings, policy, probe)));
            }
        }

        return refusals.Count == 0 ? FeatureActivationDecision.Allowed : new(refusals);
    }

    /// <summary>
    /// The migrate policy the way a shell would resolve it, not the way this guard's own container would:
    /// this type is composed into the host container (see
    /// <c>ModularityEntityFrameworkServiceCollectionExtensions</c>), so <c>services.GetService&lt;IConfiguration&gt;</c>
    /// is the host's configuration only. <c>EfMigrateOptions</c> documents the real contract — in a CShells
    /// host, a shell's own <c>Configuration</c> node wins over the host's whenever it defines the section at
    /// all — so this applies the same rule to <paramref name="shellConfiguration"/>, that node: if the shell's
    /// <c>Migrate</c> section exists, it decides the policy on its own; otherwise the host's does. Both are
    /// parsed through <see cref="EfMigrateOptions.Resolve"/>, so an unparseable value refuses identically
    /// whichever layer it came from.
    /// </summary>
    private EfMigratePolicy ResolveMigratePolicy(IConfiguration? shellConfiguration)
    {
        if (shellConfiguration is not null && shellConfiguration.GetSection(EfMigrateOptions.SectionName).Exists())
            return EfMigrateOptions.Resolve(shellConfiguration);

        return EfMigrateOptions.Resolve(HostConfiguration);
    }

    private IConfiguration? HostConfiguration => (IConfiguration?)services.GetService(typeof(IConfiguration));

    /// <summary>
    /// An <see cref="IConfiguration"/> over the shell's own <c>Configuration</c> node, or <see langword="null"/>
    /// when the shell declares none — a store that tracks no such node, or a shell that overrides nothing,
    /// looks the same here: there is no shell-level section to prefer over the host's.
    /// </summary>
    private static IConfiguration? BuildShellConfiguration(JsonElement configuration)
    {
        if (configuration.ValueKind is not JsonValueKind.Object)
            return null;

        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(configuration.GetRawText()));
        return new ConfigurationBuilder().AddJsonStream(stream).Build();
    }

    /// <summary>
    /// The enabled feature(s) whose configuration decides how <paramref name="module"/> connects, and so
    /// what this guard probes. Ordinarily that is the feature itself. A feature with no <c>Provider</c>
    /// setting of its own — <c>WorkflowsDashboardPortfolioEntityFrameworkCoreFeature</c> reads two modules' contexts
    /// and registers neither module's migrations — is evaluated through whichever enabled features in the
    /// same shell do register them. When none is enabled, this yields nothing and the guard passes
    /// for that module: the feature's own startup check is what refuses a dashboard whose backends are not
    /// EF-owned, and it can say so with the shell's whole composition in view.
    /// </summary>
    private static IEnumerable<(string Feature, JsonElement Configuration, bool FollowsHostProvider)> Sources(
        FeatureApplyItem feature,
        EfFeatureModuleUsage usage,
        string module,
        IReadOnlyList<FeatureApplyItem> enabled,
        IReadOnlyList<EfFeatureModuleUsage> usages)
    {
        if (usage.DeclaresProvider)
            return [(feature.Id, feature.Configuration, usage.FollowsHostProvider)];

        return enabled
            .Select(candidate => (Candidate: candidate, Usage: Find(usages, candidate.Id)))
            .Where(other =>
                other.Usage is { DeclaresProvider: true } &&
                other.Usage.Modules.Contains(module, StringComparer.OrdinalIgnoreCase))
            .Select(other => (other.Candidate.Id, other.Candidate.Configuration, other.Usage!.FollowsHostProvider));
    }

    private async Task<Probe> ProbeAsync(
        EfModuleDescriptor descriptor,
        Settings settings,
        EfMigratePolicy policy,
        CancellationToken cancellationToken)
    {
        // An engine this host cannot bind is a refusal whatever the policy says: the feature
        // cannot start on a provider that is not there, and finding that out opens no database.
        if (EfRelationalProviderBinding.DescribeBindingFailure(settings.Provider) is { } binding)
            return new(Verdict.Unbindable, Redact(binding, settings));

        // Under AutoMigrate an unsupported provider is the feature's own startup's to report, as it always was;
        // under Validate it is a refusal.
        if (descriptor.ProviderContext(settings.Provider) is not { } contextType)
            return policy is EfMigratePolicy.AutoMigrate ? Probe.Current : new(Verdict.Unsupported);

        string connection;
        string? schema;
        try
        {
            connection = EfConnectionDefaults.ResolveConnectionString(
                services,
                descriptor.Owner,
                settings.Provider,
                settings.ConnectionString,
                settings.ConnectionName,
                descriptor.DefaultConnectionName,
                descriptor.DefaultSqliteConnectionString);
            schema = EfSchema.Resolve(services, descriptor.Owner, settings.Provider, settings.Schema);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // These are this build's own messages, naming a connection's *name* or a schema rather than a
            // connection string — and redacted all the same, because "this one cannot leak" is exactly the
            // assumption this guard declines to make.
            return new(Verdict.Unresolved, Redact(failure.Message, settings));
        }

        try
        {
            await using var context = CreateContext(descriptor, contextType, settings.Provider, connection, schema);
            // Under AutoMigrate the module's own migrator brings the schema current at Prepare, so pending
            // migrations are nothing to refuse and the history table is not read — except to learn whether a
            // contracting migration its family is not yet finalized for is pending, which the migrator would refuse at
            // Prepare too. Under Validate the same refusal comes from EfDatabaseMigrator.
            if (policy is EfMigratePolicy.Validate)
                await EfDatabaseMigrator.ApplyAsync(
                    context,
                    EfRelationalProviderBinding.ExpectedProviderName(settings.Provider),
                    EfMigratePolicy.Validate,
                    cancellationToken);
            else if (await EfContractingMigrationCheck.FindRefusalAsync(context, pending: null, cancellationToken) is { } withheld)
                return new(Verdict.ContractingWithheld, withheld.Message);
            // Under both policies: a family finalized at a version this host cannot read would be refused at Prepare,
            // so saving the request now would be the half-applied state this guard exists to prevent.
            var families = EfSchemaModuleFamilies.For(descriptor.Name, descriptor.Assembly);
            return await EfSchemaFinalizationCheck.FindRefusalAsync(context, families, cancellationToken) is { } refusal
                ? new(Verdict.Unfinalizable, refusal.Message)
                : Probe.Current;
        }
        catch (EfContractingMigrationRefusedException withheld)
        {
            // Pending, but not appliable yet either, so it is not reported as Pending: that names an `apply` which
            // would refuse it too. Its message is built from names and version labels alone.
            return new(Verdict.ContractingWithheld, withheld.Message);
        }
        catch (EfPendingMigrationsException)
        {
            // EfDatabaseMigrator's own fail-closed signal: the database was reached and read, and its
            // history says migrations are outstanding. Caught by that dedicated type rather than by
            // InvalidOperationException, so the failure below — which is a failure to read the database at
            // all — is never reported as a pending migration, nor the other way round.
            return new(Verdict.Pending);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // Fail closed: a database that cannot be opened, or whose history table cannot be
            // read, is treated as having every migration pending rather than optimistically as current.
            // Only the failure's type travels into the refusal; a driver's message is the one realistic
            // path for a credential to reach an operator, and no redaction pattern is proof that it did not.
            return new(Verdict.Unreadable, failure.GetType().Name);
        }
    }

    private DbContext CreateContext(
        EfModuleDescriptor descriptor,
        Type contextType,
        string provider,
        string connection,
        string? schema)
    {
        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(contextType))!;
        EfRelationalProviderBinding.UseMigrationsFrom(
            builder,
            provider,
            connection,
            descriptor.HistoryTableName,
            descriptor.Assembly,
            schema,
            services.GetService<IPostgreSqlDataSources>());
        return (DbContext)Activator.CreateInstance(contextType, builder.Options)!;
    }

    private static string Describe(
        string feature,
        EfModuleDescriptor descriptor,
        string configuredBy,
        Settings settings,
        EfMigratePolicy configuredPolicy,
        Probe probe)
    {
        var via = string.Equals(configuredBy, feature, StringComparison.OrdinalIgnoreCase)
            ? ""
            : $" (configured by enabled feature '{configuredBy}', which registers that module's migrations)";
        var head = $"Feature '{feature}' depends on EF module '{descriptor.Name}'{via}";
        var policy = $"'{EfMigrateOptions.SectionName}:{nameof(EfMigrateOptions.Policy)}={nameof(EfMigratePolicy.Validate)}'";

        return probe.Verdict switch
        {
            Verdict.Pending =>
                $"{head} which has migrations that are not applied to its database, and this host runs {policy}. " +
                $"Nothing was saved. Apply them out of process, then enable the feature again:{Environment.NewLine}  " +
                Commands(descriptor, settings.Provider),
            Verdict.Unreadable when configuredPolicy is EfMigratePolicy.AutoMigrate =>
                $"{head} whose database could not be reached ({probe.Detail}), so its schema finalization record " +
                "could not be read, and a feature is never enabled on the assumption that nothing it cannot read has " +
                "been finalized. Nothing was saved. Check that module's connection settings, then enable the feature again.",
            Verdict.Unreadable =>
                $"{head} whose database could not be reached ({probe.Detail}), so every migration is treated as " +
                $"pending while this host runs {policy}. Nothing was saved. Check that module's connection " +
                $"settings, apply its migrations, then enable the feature again:{Environment.NewLine}  " +
                Commands(descriptor, settings.Provider),
            Verdict.Unfinalizable or Verdict.ContractingWithheld =>
                $"{head}. {probe.Detail} Nothing was saved.",
            Verdict.Unresolved =>
                $"{head} whose database connection could not be resolved: {probe.Detail} Nothing was saved.",
            Verdict.Unsupported =>
                $"{head} which does not support the '{settings.Provider}' provider it is configured for. Nothing was saved.",
            Verdict.Unbindable =>
                $"{head} whose '{settings.Provider}' provider engine could not be bound: {probe.Detail} Nothing was saved.",
            // Reached only by a verdict added without a sentence to go with it, which is a refusal that
            // would otherwise be reported as an empty one.
            _ => throw new ArgumentOutOfRangeException(nameof(probe), probe.Verdict, "This verdict is not a refusal.")
        };
    }

    /// <summary>The exact command(s) that bring <paramref name="descriptor"/>'s schema current, in the order they must run.</summary>
    private static string Commands(EfModuleDescriptor descriptor, string provider)
    {
        var named = EfRelationalProviderBinding.Select(provider, descriptor.Name, "Sqlite", "SqlServer", "PostgreSql", "MySql");
        // EF cannot emit an idempotent script for SQLite, so `script` refuses that provider outright.
        // Naming it here would name a command that cannot run; `apply` is the path for a SQLite deployment.
        var bringCurrent = EfRelationalProviderBinding.Normalize(provider) == "sqlite"
            ? EfPersistenceCommand.Apply(host: null, descriptor.Name, named)
            : EfPersistenceCommand.Script(host: null, descriptor.Name, named);

        // A module that declares a post-migration action is not current until that has run too, and only
        // `post-migrate` ever runs one — so the whole path is named rather than only its first step.
        return descriptor.PostMigration.Count == 0
            ? bringCurrent
            : $"{bringCurrent}{Environment.NewLine}  {EfPostMigrationActions.CommandFor(descriptor.Name, named)}";
    }

    /// <summary>
    /// Defense in depth on every piece of borrowed text: whatever it says, the values this request carries
    /// are scrubbed out of it before an operator can read it.
    /// </summary>
    private static string Redact(string text, Settings settings) =>
        EfToolingRedaction.Redact(text, settings.ConnectionString ?? "");

    private static EfFeatureModuleUsage? Find(IReadOnlyList<EfFeatureModuleUsage> usages, string feature) =>
        usages.FirstOrDefault(usage => string.Equals(usage.Feature, feature, StringComparison.OrdinalIgnoreCase));

    private enum Verdict
    {
        /// <summary>Nothing outstanding, or nothing this guard looks at under the configured policy.</summary>
        Current,
        Pending,
        Unreadable,
        Unresolved,
        Unsupported,
        Unbindable,

        /// <summary>A schema family's finalized or completion version is one this host cannot read.</summary>
        Unfinalizable,

        /// <summary>
        /// A pending contracting migration's schema family is not yet finalized at the version its opt-out names, so the
        /// module's pending batch would be refused at Prepare.
        /// </summary>
        ContractingWithheld
    }

    private sealed record Probe(Verdict Verdict, string? Detail = null)
    {
        public static readonly Probe Current = new(Verdict.Current);
    }

    /// <summary>The four settings every mapped feature carries, as the request spells them.</summary>
    private sealed record Settings(string Provider, string? ConnectionString, string? ConnectionName, string? Schema)
    {
        public static Settings From(JsonElement configuration, string? hostProvider) =>
            new(
                Read(configuration, ProviderSetting) is { } provider && !string.IsNullOrWhiteSpace(provider)
                    ? provider
                    : hostProvider ?? EfProviderAgreement.UnsetProvider,
                Read(configuration, ConnectionStringSetting),
                Read(configuration, ConnectionNameSetting),
                Read(configuration, SchemaSetting));

        /// <summary>A separator no connection string, provider name or schema can contain.</summary>
        private const char Separator = '\u001f';

        /// <summary>
        /// What makes two probes the same question, so one module shared by nine enabled features is opened
        /// once rather than nine times.
        /// </summary>
        public string Key(EfModuleDescriptor descriptor, EfMigratePolicy policy) =>
            string.Join(Separator, descriptor.Name, policy.ToString(), Provider, ConnectionString, ConnectionName, Schema);

        /// <summary>
        /// Matched case-insensitively, the way CShells' own feature binder matches a configuration key to
        /// the property it sets.
        /// </summary>
        private static string? Read(JsonElement configuration, string name)
        {
            if (configuration.ValueKind is not JsonValueKind.Object)
                return null;

            foreach (var property in configuration.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    return property.Value.ValueKind is JsonValueKind.String ? property.Value.GetString() : null;

            return null;
        }
    }
}
