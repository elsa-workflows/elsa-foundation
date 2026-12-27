using Elsa.Modularity.Core.Exceptions;
using Elsa.Modularity.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Secrets;
using Elsa.Secrets.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;
using static Elsa.Modularity.EntityFrameworkCore.Tests.ActivationGuardHarness;

[assembly: EfModule("Tests.SelfConnecting", typeof(Elsa.Modularity.EntityFrameworkCore.Tests.SelfConnectingDbContext), HistoryModule = "ElsaSelfConnectingTests",
    Sqlite = typeof(Elsa.Modularity.EntityFrameworkCore.Tests.SelfConnectingDbContext), ConnectsItself = true)]
[assembly: EfModule("Tests.Repaired", typeof(Elsa.Modularity.EntityFrameworkCore.Tests.RepairedDbContext), HistoryModule = "ElsaRepairedTests",
    Sqlite = typeof(Elsa.Modularity.EntityFrameworkCore.Tests.RepairedDbContext), PostMigration = [typeof(Elsa.Modularity.EntityFrameworkCore.Tests.NeverRunAction)])]

namespace Elsa.Modularity.EntityFrameworkCore.Tests;

/// <summary>
/// What the guard refuses, what it lets through, and what it
/// never says while doing either.
/// </summary>
public sealed class EfPendingMigrationActivationGuardTests : IDisposable
{
    /// <summary>
    /// A value that appears nowhere but inside a connection string, so a test can tell "this refusal does
    /// not name the connection" apart from "this driver happened not to echo one today".
    /// </summary>
    private const string Sentinel = "SENTINEL-8c31f7";

    private readonly ActivationGuardHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Refuses_a_feature_whose_module_has_a_pending_migration_under_validate()
    {
        var connection = ConnectionTo(_harness.Database("pending"));

        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(Enabled(SecretsFeature, connection: connection)));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Equal(SecretsFeature, refusal.Feature);
        // Pinned whole rather than by keyword: this message is built only from the feature name, the module
        // name and fixed text, and an exact match is what keeps a later edit from interpolating a driver's
        // message — the one realistic way a credential would reach an operator.
        Assert.Equal(
            $"Feature '{SecretsFeature}' depends on EF module 'Secrets' which has migrations that are not applied " +
            "to its database, and this host runs 'Elsa:Persistence:EntityFramework:Migrate:Policy=Validate'. " +
            $"Nothing was saved. Apply them out of process, then enable the feature again:{Environment.NewLine}" +
            // SQLite cannot be scripted idempotently, so `apply` is what the operator is told
            // to run there; a `script` command would name one that refuses.
            $"  dotnet elsa persistence apply --host \"<host directory>\" --modules Secrets --provider Sqlite --connection-env ELSA_EF_CONNECTION",
            refusal.Reason);
    }

    /// <summary>A module that declares a post-migration action is not current until that has run, so the refusal names both steps in order.</summary>
    [Fact]
    public async Task Names_the_post_migration_step_after_the_migrations_for_a_module_that_declares_one()
    {
        var decision = await _harness.Guard(EfMigratePolicy.Validate, null, typeof(RepairedProbeFeature).Assembly)
            .EvaluateAsync(Request(Enabled("RepairedProbe", connection: ConnectionTo(_harness.Database("repaired")))));

        Assert.EndsWith(
            $"  dotnet elsa persistence apply --host \"<host directory>\" --modules Tests.Repaired --provider Sqlite --connection-env ELSA_EF_CONNECTION{Environment.NewLine}" +
            "  dotnet elsa persistence post-migrate --modules Tests.Repaired --provider Sqlite",
            Assert.Single(decision.Refusals).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Allows_the_same_feature_under_automigrate()
    {
        var connection = ConnectionTo(_harness.Database("pending"));

        var decision = await _harness.Guard(EfMigratePolicy.AutoMigrate)
            .EvaluateAsync(Request(Enabled(SecretsFeature, connection: connection)));

        Assert.True(decision.IsAllowed);
    }

    /// <summary>
    /// The guard inspects the database the module will use, so a module that names no provider is inspected on the host's. This
    /// project has no PostgreSQL provider, so the refusal names it.
    /// </summary>
    [Fact]
    public async Task Inspects_a_module_that_names_no_provider_on_the_hosts()
    {
        var decision = await _harness.Guard(EfMigratePolicy.Validate, new Dictionary<string, string?> { [EfHostProvider.ConfigurationKey] = "PostgreSql" })
            .EvaluateAsync(Request(EnabledWithoutSettings(SecretsFeature)));

        Assert.Contains(
            EfRelationalProviderBinding.DescribeBindingFailure("PostgreSql")!, Assert.Single(decision.Refusals).Reason, StringComparison.Ordinal);
    }

    /// <summary>The same request, retried after the operator applied the migrations.</summary>
    [Fact]
    public async Task Allows_the_same_feature_once_its_migrations_are_applied_out_of_process()
    {
        var connection = ConnectionTo(_harness.Database("applied"));
        var guard = _harness.Guard(EfMigratePolicy.Validate);
        var request = Request(Enabled(SecretsFeature, connection: connection));
        Assert.False((await guard.EvaluateAsync(request)).IsAllowed);

        await ApplyMigrationsAsync("Secrets", connection);

        Assert.True((await guard.EvaluateAsync(request)).IsAllowed);
    }

    /// <summary>The guard cannot know which database such a module uses, so its feature's own start applies the policy.</summary>
    [Fact]
    public async Task Leaves_a_module_that_finds_its_own_database_to_the_features_own_start()
    {
        var decision = await _harness.Guard(EfMigratePolicy.Validate, null, typeof(SelfConnectingProbeFeature).Assembly)
            .EvaluateAsync(Request(Enabled("SelfConnectingProbe", connection: ConnectionTo(_harness.Database("elsewhere")))));

        Assert.True(decision.IsAllowed);
    }

    /// <summary>
    /// An unreadable database fails closed, and says so in its own words — every
    /// migration is treated as pending rather than the schema being assumed fine.
    /// </summary>
    [Fact]
    public async Task Refuses_a_feature_whose_database_cannot_be_read_and_never_names_the_connection()
    {
        var connection = ConnectionTo(_harness.UnreadableDatabase($"unreadable-{Sentinel}"));

        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(Enabled(SecretsFeature, connection: connection)));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Equal(SecretsFeature, refusal.Feature);
        Assert.Contains($"Feature '{SecretsFeature}' depends on EF module 'Secrets' whose database could not be reached", refusal.Reason, StringComparison.Ordinal);
        // The failure's type, not its message: a driver's text never enters the refusal at all. This is the
        // assertion that pins it — a corrupt SQLite file's own message happens to quote nothing back, so the
        // sentinel check below cannot fail here however the message were built. The test after this one
        // drives a failure that does quote the connection back.
        Assert.Contains($"({nameof(SqliteException)})", refusal.Reason, StringComparison.Ordinal);
        Assert.EndsWith("--modules Secrets --provider Sqlite --connection-env ELSA_EF_CONNECTION", refusal.Reason, StringComparison.Ordinal);
        AssertNothingLeaked(connection, decision);
    }

    /// <summary>
    /// The leak path that actually exists: a driver failure whose own message quotes the connection string
    /// back. SQLite's connection-string parser does exactly that for a keyword it does not know, so this
    /// drives a real echo rather than trusting that no driver ever produces one — the assertion that the
    /// refusal is free of it then means something, where against a failure that echoes nothing it would not.
    /// </summary>
    [Fact]
    public async Task Never_carries_a_driver_message_that_echoes_the_connection_into_a_refusal()
    {
        var connection = $"{ConnectionTo(_harness.Database("echo"))};Unknown{Sentinel}=1";

        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(Enabled(SecretsFeature, connection: connection)));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Contains("whose database could not be reached", refusal.Reason, StringComparison.Ordinal);
        AssertNothingLeaked(connection, decision);
    }

    /// <summary>
    /// Fail closed under AutoMigrate too (#2093): the guard now opens the database to read
    /// the finalization record, so the same unreadable database that refuses under Validate refuses under AutoMigrate
    /// too, fail closed, in words that name the record rather than pending migrations, and still never the connection.
    /// </summary>
    [Fact]
    public async Task Refuses_an_unreadable_database_under_automigrate_too_because_its_finalization_record_cannot_be_read()
    {
        var connection = ConnectionTo(_harness.UnreadableDatabase($"unreadable-{Sentinel}"));
        var request = Request(Enabled(SecretsFeature, connection: connection));

        Assert.False((await _harness.Guard(EfMigratePolicy.Validate).EvaluateAsync(request)).IsAllowed);
        var decision = await _harness.Guard(EfMigratePolicy.AutoMigrate).EvaluateAsync(request);

        var refusal = Assert.Single(decision.Refusals);
        Assert.Contains("whose database could not be reached", refusal.Reason, StringComparison.Ordinal);
        Assert.Contains("schema finalization record could not be read", refusal.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("pending", refusal.Reason, StringComparison.Ordinal);
        AssertNothingLeaked(connection, decision);
    }

    /// <summary>
    /// Under both policies, a feature whose module's family is finalized at a version this
    /// host cannot read is refused before anything is saved, naming the feature, the module, the family, the finalized
    /// version, the versions this host reads and the remedy; one it can read passes, so the refusal is not blanket.
    /// </summary>
    [Theory]
    [InlineData(EfMigratePolicy.Validate)]
    [InlineData(EfMigratePolicy.AutoMigrate)]
    public async Task Refuses_under_both_policies_a_feature_whose_module_is_finalized_at_a_version_this_host_cannot_read(EfMigratePolicy policy)
    {
        var connection = ConnectionTo(_harness.Database($"finalized-{Sentinel}"));
        var unreadableVersion = $"{Version.Parse(SecretsEfModule.SchemaVersion).Major + 1}.0.0";
        await FinalizeAsync("Secrets", connection, SecretsEfModule.SchemaFamily,
            [.. SecretsEfModule.Chain.ReadableVersions, unreadableVersion], unreadableVersion);

        var decision = await _harness.Guard(policy).EvaluateAsync(Request(Enabled(SecretsFeature, connection: connection)));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Equal(SecretsFeature, refusal.Feature);
        Assert.Equal(
            $"Feature '{SecretsFeature}' depends on EF module 'Secrets'. EF module 'Secrets' cannot activate: schema family " +
            $"'{SecretsEfModule.SchemaFamily}' is finalized at '{unreadableVersion}' in this database, and this host reads only " +
            $"[{string.Join(", ", SecretsEfModule.Chain.ReadableVersions)}]. Rows at '{unreadableVersion}' may exist, and this host cannot read them. Run a version of the " +
            $"module that reads '{unreadableVersion}', or restore a database backup taken before '{unreadableVersion}' was finalized. Nothing was saved.",
            refusal.Reason);
        AssertNothingLeaked(connection, decision);
    }

    [Theory]
    [InlineData(EfMigratePolicy.Validate, "1.0.0")]
    [InlineData(EfMigratePolicy.AutoMigrate, "1.0.0")]
    [InlineData(EfMigratePolicy.Validate, SecretsEfModule.SchemaVersion)]
    [InlineData(EfMigratePolicy.AutoMigrate, SecretsEfModule.SchemaVersion)]
    public async Task Allows_under_both_policies_a_feature_whose_module_is_finalized_at_a_version_this_host_reads(EfMigratePolicy policy, string finalizedVersion)
    {
        var connection = ConnectionTo(_harness.Database("readable"));
        await FinalizeAsync("Secrets", connection, SecretsEfModule.SchemaFamily,
            [.. SecretsEfModule.Chain.ReadableVersions], finalizedVersion);

        Assert.True((await _harness.Guard(policy).EvaluateAsync(Request(Enabled(SecretsFeature, connection: connection)))).IsAllowed);
    }

    /// <summary>
    /// A family complete only from a version this host cannot read
    /// is refused as an unreadable finalized version is, although this host reads the finalized version itself.
    /// </summary>
    [Theory]
    [InlineData(EfMigratePolicy.Validate)]
    [InlineData(EfMigratePolicy.AutoMigrate)]
    public async Task Refuses_under_both_policies_a_family_complete_only_from_a_version_this_host_no_longer_reads(EfMigratePolicy policy)
    {
        var connection = ConnectionTo(_harness.Database("incomplete"));
        await FinalizeAsync("Secrets", connection, SecretsEfModule.SchemaFamily,
            ["0.9.0", .. SecretsEfModule.Chain.ReadableVersions], SecretsEfModule.SchemaVersion);

        var refusal = Assert.Single((await _harness.Guard(policy).EvaluateAsync(Request(Enabled(SecretsFeature, connection: connection)))).Refusals);

        Assert.Contains($"is complete only from '0.9.0' in this database, and this host reads only [{string.Join(", ", SecretsEfModule.Chain.ReadableVersions)}]", refusal.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// An engine this host cannot bind is a refusal whatever the policy is — the one thing
    /// AutoMigrate does not wave through. This test project references exactly one provider package, so
    /// SqlServer is genuinely unbindable here rather than mocked into being.
    /// </summary>
    [Theory]
    [InlineData(EfMigratePolicy.Validate)]
    [InlineData(EfMigratePolicy.AutoMigrate)]
    public async Task Refuses_a_provider_engine_that_cannot_bind_under_either_policy(EfMigratePolicy policy)
    {
        var decision = await _harness.Guard(policy)
            .EvaluateAsync(Request(Enabled(SecretsFeature, provider: "SqlServer", connection: $"Server=.;Password={Sentinel}")));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Contains("'SqlServer' provider engine could not be bound", refusal.Reason, StringComparison.Ordinal);
        Assert.Contains("Microsoft.EntityFrameworkCore.SqlServer", refusal.Reason, StringComparison.Ordinal);
        AssertNothingLeaked($"Server=.;Password={Sentinel}", decision);
    }

    /// <summary>A connection this host cannot resolve is refused too, and names the setting rather than a value.</summary>
    [Fact]
    public async Task Refuses_a_feature_whose_connection_name_resolves_to_nothing()
    {
        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(Enabled(SecretsFeature, connectionName: "NoSuchConnection")));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Contains("whose database connection could not be resolved", refusal.Reason, StringComparison.Ordinal);
        Assert.Contains("'NoSuchConnection'", refusal.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// The dashboard feature has no Provider or connection of its own, and neither of the features
    /// that register its two modules' migrations is enabled, so the guard passes and leaves the refusal to
    /// the feature's own startup check.
    /// </summary>
    [Fact]
    public async Task Passes_a_feature_with_no_settings_of_its_own_when_no_enabled_feature_registers_its_modules()
    {
        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(EnabledWithoutSettings(DashboardFeature)));

        Assert.True(decision.IsAllowed);
    }

    /// <summary>
    /// The other half of the dashboard case: with a registering feature enabled, that feature's configuration is what
    /// the dashboard is evaluated through — and the refusal names both, so an operator can see why a
    /// feature carrying no connection settings was refused over a database.
    /// </summary>
    [Fact]
    public async Task Evaluates_a_feature_with_no_settings_of_its_own_through_the_enabled_feature_that_registers_its_module()
    {
        var connection = ConnectionTo(_harness.Database("runtime-pending"));

        var decision = await _harness.Guard(EfMigratePolicy.Validate).EvaluateAsync(Request(
            EnabledWithoutSettings(DashboardFeature),
            Enabled(RuntimeFeature, connection: connection)));

        Assert.Equal(
            new[] { DashboardFeature, RuntimeFeature },
            decision.Refusals.Select(refusal => refusal.Feature).Order(StringComparer.Ordinal).ToArray());
        var dashboard = Assert.Single(decision.Refusals, refusal => refusal.Feature == DashboardFeature);
        Assert.Contains($"depends on EF module 'Workflows.Runtime' (configured by enabled feature '{RuntimeFeature}'", dashboard.Reason, StringComparison.Ordinal);
        // Its other module has no enabled registering feature, so it produces nothing at all.
        Assert.DoesNotContain("Workflows.Design", dashboard.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ignores_a_feature_no_UsesEfModule_maps_to_a_module()
    {
        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(Enabled("SomeFeatureWithNoEfModule", connection: ConnectionTo(_harness.Database("unused")))));

        Assert.True(decision.IsAllowed);
    }

    /// <summary>A feature the request turns off is not being activated, whatever its module's schema says.</summary>
    [Fact]
    public async Task Ignores_a_feature_the_request_disables()
    {
        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(Disabled(SecretsFeature, connection: ConnectionTo(_harness.Database("pending")))));

        Assert.True(decision.IsAllowed);
    }

    /// <summary>
    /// Finding 2: the guard evaluates every feature the request leaves enabled, not only the ones it turns
    /// on, so a request that disables an unrelated feature is still refused by an already-enabled feature
    /// whose module has a pending migration. Kept on purpose — refusing early beats saving a shell whose
    /// reload would then fail, and disabling the offending feature is still how an operator recovers — but
    /// unspecified by the FRs, so this pins it rather than leaving it to change silently.
    /// </summary>
    [Fact]
    public async Task Refuses_a_request_that_only_disables_an_unrelated_feature_while_another_enabled_feature_has_a_pending_migration()
    {
        var connection = ConnectionTo(_harness.Database("pending"));

        var decision = await _harness.Guard(EfMigratePolicy.Validate).EvaluateAsync(Request(
            Enabled(SecretsFeature, connection: connection),
            Disabled("SomeUnrelatedFeatureWithNoEfModule")));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Equal(SecretsFeature, refusal.Feature);
    }

    /// <summary>
    /// Finding 1: the guard's own container only ever carries the host's configuration (it is composed
    /// there, not into any shell's), so the policy it must honor is the one a shell would actually resolve —
    /// its own <c>Configuration</c> node when that node defines the <c>Migrate</c> section, the host's
    /// otherwise (see <c>EfMigrateOptions</c>). A shell that declares AutoMigrate over a host running
    /// Validate must not be refused for migrations its own migrator applies at Prepare.
    /// </summary>
    [Fact]
    public async Task Allows_a_shell_that_declares_automigrate_over_a_host_running_validate_despite_pending_migrations()
    {
        var connection = ConnectionTo(_harness.Database("shell-automigrate"));

        var decision = await _harness.Guard(EfMigratePolicy.Validate)
            .EvaluateAsync(Request(EfMigratePolicy.AutoMigrate, Enabled(SecretsFeature, connection: connection)));

        Assert.True(decision.IsAllowed);
    }

    /// <summary>
    /// Finding 1's other direction: a shell that declares Validate over a host running AutoMigrate must be
    /// refused here, rather than silently passing and falling back to the later, post-save Prepare-phase
    /// refusal, the worse path.
    /// </summary>
    [Fact]
    public async Task Refuses_a_shell_that_declares_validate_over_a_host_running_automigrate()
    {
        var connection = ConnectionTo(_harness.Database("shell-validate"));

        var decision = await _harness.Guard(EfMigratePolicy.AutoMigrate)
            .EvaluateAsync(Request(EfMigratePolicy.Validate, Enabled(SecretsFeature, connection: connection)));

        var refusal = Assert.Single(decision.Refusals);
        Assert.Equal(SecretsFeature, refusal.Feature);
    }

    /// <summary>
    /// A cancelled request is not a refused one: reporting the operator's own cancellation as a refusal
    /// would name a schema problem that was never diagnosed.
    /// </summary>
    [Fact]
    public async Task Propagates_cancellation_instead_of_reporting_it_as_a_refusal()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _harness.Guard(EfMigratePolicy.Validate).EvaluateAsync(
                Request(Enabled(SecretsFeature, connection: ConnectionTo(_harness.Database("pending")))),
                cancellation.Token));
    }

    /// <summary>
    /// Every place a refusal can be read: the decision, the exception the feature-management service builds
    /// from it including any inner exception, and every log line written through the guard's own container.
    /// </summary>
    private void AssertNothingLeaked(string connection, FeatureActivationDecision decision)
    {
        var exception = new FeatureActivationRefusedException(decision.Refusals);
        foreach (var text in decision.Refusals.Select(refusal => refusal.Reason).Append(exception.ToString()).Concat(_harness.Logs.Lines))
        {
            Assert.DoesNotContain(Sentinel, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(connection, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Data Source", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>A feature whose module finds its own database.</summary>
[UsesEfModule("Tests.SelfConnecting")]
public sealed class SelfConnectingProbeFeature
{
    public string Provider { get; set; } = "Sqlite";
}

public sealed class SelfConnectingDbContext(DbContextOptions<SelfConnectingDbContext> options) : DbContext(options);

[DbContext(typeof(SelfConnectingDbContext))]
[Migration("20261224000000_Initial")]
public sealed class SelfConnectingInitial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }
}

/// <summary>A feature whose module declares a post-migration action.</summary>
[UsesEfModule("Tests.Repaired")]
public sealed class RepairedProbeFeature
{
    public string Provider { get; set; } = "Sqlite";
    public string? ConnectionString { get; set; }
}

public sealed class RepairedDbContext(DbContextOptions<RepairedDbContext> options) : DbContext(options);

[DbContext(typeof(RepairedDbContext))]
[Migration("20260101000000_Initial")]
public sealed class RepairedInitial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }
}

/// <summary>The guard only names the step, so neither member is reached.</summary>
public sealed class NeverRunAction : IEfPostMigrationAction
{
    public string Id => "repair";
    public string Kind => "test";
    public string RequiredWhen => "never-reached";
    public string Audit => "test";

    public Task<bool> AuditAsync(DbContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RunAsync(DbContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
