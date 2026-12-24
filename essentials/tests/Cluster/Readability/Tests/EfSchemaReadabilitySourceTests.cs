using System.Reflection;
using Elsa.Cluster.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Schema;
using Elsa.Persistence.Schema.SchemaFinalization;
using Elsa.Testing;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Elsa.Cluster.Readability.Tests;

/// <summary>
/// A host reports one entry for each schema family whose declaration it has loaded, from
/// any load context, at the versions every loaded declaration of it can read, and nothing it has not loaded.
/// </summary>
public sealed class EfSchemaReadabilitySourceTests : IDisposable
{
    private const string Publishing = "Workflows.Publishing";
    private const string Runtime = "Workflows.Runtime";

    private static readonly Assembly PublishingModule = typeof(PublishingSnapshotReviewDbContext).Assembly;
    private static readonly Assembly RuntimeModule = typeof(RuntimeDbContext).Assembly;

    // Pinned to each family's own constants rather than read back from the declarations under test, so a family whose
    // declaration is dropped, or declared at another version, is caught here.
    private static readonly ReadabilityEntry[] PublishingFamilies =
    [
        new(PublishingLedgerEfModule.SchemaFamily, Publishing, [PublishingLedgerEfModule.LegacyContentSchemaVersion, PublishingLedgerEfModule.ContentSchemaVersion]),
        new(PublishingPolicyProjectionEfModule.SchemaFamily, Publishing, [PublishingPolicyProjectionEfModule.SchemaVersion]),
        new(PublishingSnapshotReviewEfModule.SchemaFamily, Publishing, [PublishingSnapshotReviewEfModule.SchemaVersion])
    ];

    private static readonly ReadabilityEntry[] RuntimeFamilies =
    [
        new(BookmarkStateEfModule.SchemaFamily, Runtime, [BookmarkStateEfModule.SchemaVersion]),
        new(RuntimeActivationSlotEfModule.SchemaFamily, Runtime, [RuntimeActivationSlotEfModule.SchemaVersion]),
        new(RuntimeActivityExecutionEfModule.SchemaFamily, Runtime, [RuntimeActivityExecutionEfModule.SchemaVersion]),
        new(RuntimeArtifactEfModule.SchemaFamily, Runtime, [RuntimeArtifactEfModule.SchemaVersion, RuntimeArtifactEfModule.ScopedPublicationSchemaVersion]),
        new("RuntimeAuthoredEventCohort", Runtime, ["1.0.0"]),
        new(RuntimeBackgroundActivityWorkEfModule.SchemaFamily, Runtime, [RuntimeBackgroundActivityWorkEfModule.SchemaVersion]),
        new("RuntimeHistory", Runtime, ["1.0.0"]),
        new("RuntimeKernelEventPublication", Runtime, ["1.0.0"]),
        new("RuntimeKernelExecutablePin", Runtime, ["1.0.0"]),
        new("RuntimeKernelExecutableProtection", Runtime, ["1.0.0"]),
        new("RuntimeKernelScheduleControl", Runtime, ["1.0.0", "1.1.0"]),
        new("RuntimeKernelScheduleOccurrence", Runtime, ["1.0.0", "1.1.0", "1.2.0", "1.3.0"]),
        // Model state/input is a separately versioned family; keep this expectation independent of discovery.
        new("RuntimeModelState", Runtime, ["1.0.0", "1.1.0"]),
        new(RuntimeOperationalStateEfModule.SchemaFamily, Runtime,
        [
            RuntimeOperationalStateEfModule.SchemaVersion,
            RuntimeOperationalStateEfModule.StandaloneScheduleSchemaVersion,
            RuntimeOperationalStateEfModule.TimerHistorySchemaVersion
        ]),
        // The adoption's checked chain retains the legacy reader while adding the durable-cohort format.
        // Keep the predecessor literal independent of the discovered declaration so losing that reader fails here.
        new(RuntimePostCommitOutboxEfModule.SchemaFamily, Runtime, ["1.0.0", RuntimePostCommitOutboxEfModule.StimulusSchemaVersion, RuntimePostCommitOutboxEfModule.SchemaVersion]),
        new("RuntimeRegisteredWaitAcknowledgment", Runtime, ["1.0.0"]),
        new("RuntimeSchedulerWork", Runtime, ["1.0.0", "2.0.0", "3.0.0", "4.0.0"]),
        new(RuntimeSchedulerPoisonEfModule.SchemaFamily, Runtime, [RuntimeSchedulerPoisonEfModule.SchemaVersion]),
        new(RuntimeTriggerBindingEfModule.SchemaFamily, Runtime, [RuntimeTriggerBindingEfModule.SchemaVersion, RuntimeTriggerBindingEfModule.SemanticReservationsSchemaVersion]),
        new(RuntimeWorkflowAlterationEfModule.SchemaFamily, Runtime, [RuntimeWorkflowAlterationEfModule.SchemaVersion]),
        new(RuntimeWorkflowDispatchEfModule.SchemaFamily, Runtime, [RuntimeWorkflowDispatchEfModule.SchemaVersion]),
        new(RuntimeWorkflowExecutionEfModule.SchemaFamily, Runtime, ["1.0.0", "2.0.0", "2.1.0"]),
        new(RuntimeWorkflowTestScopeEfModule.SchemaFamily, Runtime, [RuntimeWorkflowTestScopeEfModule.SchemaVersion]),
        new("StandaloneTriggers", Runtime, ["1.0.0", "1.1.0"]),
        new("UserTasks", Runtime, ["1.0.0"])
    ];

    private readonly List<PackageLoadContext> _packages = [];

    [Fact]
    public void A_host_with_two_modules_reports_exactly_their_families_at_their_versions() =>
        Assert.Equal(Ordered([.. PublishingFamilies, .. RuntimeFamilies]), Read(PublishingModule, RuntimeModule).Entries);

    [Fact]
    public void A_host_missing_a_module_does_not_report_its_families()
    {
        var entries = Read(PublishingModule).Entries;

        Assert.Equal(Ordered(PublishingFamilies), entries);
        Assert.DoesNotContain(entries, entry => entry.EfModule == Runtime);
    }

    [Fact]
    public void A_host_that_has_loaded_no_module_reports_an_empty_section() =>
        Assert.Empty(Read().Entries);

    [Fact]
    public async Task What_the_process_has_loaded_is_what_the_host_reports()
    {
        // Naming a type of the module is what loads it; its constants alone compile into this assembly.
        _ = RuntimeModule;

        var entries = (await new EfSchemaReadabilitySource().ReadAsync()).Entries;

        Assert.All(RuntimeFamilies, family => Assert.Contains(family, entries));
    }

    [Fact]
    public void No_entry_names_a_database_or_an_observed_finalized_version_before_a_finalization_record_is_read() =>
        Assert.All(Read(PublishingModule, RuntimeModule).Entries, entry =>
        {
            Assert.Null(entry.DatabaseIdentity);
            Assert.Null(entry.ObservedFinalizedVersion);
        });

    /// <summary>
    /// Read through the finalization gate, an entry names the database and the finalized version the host read,
    /// but names no database while the host is reading one it has not read before, or once it serves two, since an entry
    /// naming one would not be counted for the other and would let the other finalize what this host cannot read.
    /// </summary>
    [Fact]
    public void An_entry_names_the_database_this_host_read_only_while_that_is_the_one_database_it_serves()
    {
        var observations = new EfSchemaFinalizationObservations();
        var family = RuntimeArtifactEfModule.SchemaFamily;
        ReadabilityEntry Entry() => EfSchemaReadabilitySource.Read(EfSchemaFamilyCatalog.Discover([RuntimeModule]), observations: observations)
            .Entries.Single(entry => entry.Family == family);

        observations.BeginActivation([family]);
        observations.Observe(family, "database-a", "1.0.0");
        Assert.Null(Entry().DatabaseIdentity);
        observations.EndActivation([family]);
        Assert.Equal(("database-a", "1.0.0"), (Entry().DatabaseIdentity, Entry().ObservedFinalizedVersion));
        Assert.Equal([RuntimeArtifactEfModule.SchemaVersion, RuntimeArtifactEfModule.ScopedPublicationSchemaVersion], Entry().ReadableVersions);

        observations.Observe(family, "database-b", "1.0.0");
        Assert.Equal((null, "1.0.0"), (Entry().DatabaseIdentity, Entry().ObservedFinalizedVersion));
    }

    /// <summary>
    /// An entry says whether the family's module is active in this host, so the
    /// backfill's settle condition can leave out a host that only loads the declaration. Loading it
    /// keeps it in the report, and so in every readability count.
    /// </summary>
    [Fact]
    public void An_entry_says_its_module_is_active_only_while_a_gate_of_the_host_has_it_admitted()
    {
        var observations = new EfSchemaFinalizationObservations();
        var family = RuntimeArtifactEfModule.SchemaFamily;
        var gate = new StubGate();
        ReadabilityEntry Entry() => EfSchemaReadabilitySource.Read(EfSchemaFamilyCatalog.Discover([RuntimeModule]), observations: observations)
            .Entries.Single(entry => entry.Family == family);

        Assert.False(Entry().ModuleActive);

        observations.Observe(family, "database-a", "1.0.0");
        Assert.False(Entry().ModuleActive);

        observations.Activate(gate, "database-a", [family]);
        Assert.True(Entry().ModuleActive);

        observations.Deactivate(gate, [family]);
        Assert.False(Entry().ModuleActive);
        Assert.Equal([RuntimeArtifactEfModule.SchemaVersion, RuntimeArtifactEfModule.ScopedPublicationSchemaVersion], Entry().ReadableVersions);
    }

    /// <summary>
    /// A source with no observations to ask cannot tell which modules are active, so it leaves them all active: the
    /// direction that counts the member in the backfill's settle condition, where saying inactive could let it pass early.
    /// </summary>
    [Fact]
    public void A_source_with_no_observations_reports_every_entry_active()
    {
        var entries = EfSchemaReadabilitySource.Read(EfSchemaFamilyCatalog.Discover([RuntimeModule])).Entries;

        Assert.NotEmpty(entries);
        Assert.All(entries, entry => Assert.True(entry.ModuleActive));
    }

    /// <summary>
    /// Two tenants of one host in two databases, one stopped: the entry names the database of the one still running and is
    /// active, so it does not apply to the stopped tenant's database, where this host writes nothing, and does not hold
    /// that database's settle condition back.
    /// </summary>
    [Fact]
    public void An_entry_that_names_a_running_tenants_database_does_not_apply_to_the_database_of_a_tenant_that_stopped()
    {
        var observations = new EfSchemaFinalizationObservations();
        var family = RuntimeArtifactEfModule.SchemaFamily;
        var (running, stopped) = (new StubGate(), new StubGate());
        foreach (var (gate, database) in new[] { (running, "database-x"), (stopped, "database-y") })
        {
            observations.Observe(family, database, "1.0.0");
            observations.Activate(gate, database, [family]);
        }

        observations.Deactivate(stopped, [family]);
        var entry = EfSchemaReadabilitySource.Read(EfSchemaFamilyCatalog.Discover([RuntimeModule]), observations: observations)
            .Entries.Single(entry => entry.Family == family);

        Assert.Equal(("database-x", true), (entry.DatabaseIdentity, entry.ModuleActive));
        Assert.True(entry.AppliesTo("database-x"));
        Assert.False(entry.AppliesTo("database-y"));
    }

    [Fact]
    public void Every_loaded_declaration_of_a_family_narrows_what_the_host_reports_it_can_read()
    {
        Assert.Equal(["1"], Assert.Single(EfSchemaReadabilitySource.Read([Declaration("Orders", "1"), Declaration("Orders", "1")]).Entries).ReadableVersions);

        // Two generations at different versions whose chains do not reach each other leave a family the host is counted
        // for and can read at no version: never credited with a version it cannot read.
        var generations = Assert.Single(EfSchemaReadabilitySource.Read([Declaration("Orders", "1"), Declaration("Orders", "2")]).Entries);
        Assert.Empty(generations.ReadableVersions);
    }

    /// <summary>A family shared by no single EF module reports an entry that names none, end to end
    /// through <see cref="ReadabilityEntry.EfModule"/>, rather than a sentinel value the finalization gate or a
    /// fleet-view consumer might mistake for a real module name.</summary>
    [Fact]
    public void A_shared_family_reports_an_entry_naming_no_module()
    {
        var entry = Assert.Single(EfSchemaReadabilitySource.Read([Declaration("Finalization", "1", module: null)]).Entries);

        Assert.Null(entry.EfModule);
        Assert.Equal(["1"], entry.ReadableVersions);
    }

    /// <summary>The finalization tables' family is declared in
    /// Elsa.Persistence.EntityFramework itself, shared by no single EF module, so a host that has loaded only that
    /// assembly - none of the EF modules that call <see cref="EfSchemaFinalization.MapSchemaFinalization"/> - still
    /// reports it, naming no module.</summary>
    [Fact]
    public void A_host_that_has_loaded_the_finalization_assembly_reports_its_shared_family_with_no_module() =>
        Assert.Contains(
            new ReadabilityEntry(EfSchemaFinalization.SchemaFamily, null, [EfSchemaFinalization.SchemaVersion]),
            Read(typeof(EfSchemaFinalization).Assembly).Entries);

    [Fact]
    public void Declarations_that_disagree_on_the_owning_module_report_no_readable_version_and_log_the_disagreement()
    {
        var logger = new RecordingLogger<EfSchemaReadabilitySource>();

        var section = EfSchemaReadabilitySource.Read([Declaration("Orders", "1", "Sales"), Declaration("Orders", "1", "Billing")], logger);

        // Isolated, not dropped: the malformed family still gets an entry, reading no version - the conservative
        // direction, since ReadsSchemaVersion counts and fails a host for a family it cannot read at all - rather than
        // silently missing from the report the way a thrown exception or a filtered-out family would.
        var entry = Assert.Single(section.Entries);
        Assert.Equal("Orders", entry.Family);
        Assert.Empty(entry.ReadableVersions);

        var error = Assert.Single(logger.Entries, logged => logged.Level == LogLevel.Error);
        Assert.Contains("'Sales'", error.Message, StringComparison.Ordinal);
        Assert.Contains("'Billing'", error.Message, StringComparison.Ordinal);
        Assert.Contains("Orders", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A declaration naming a module disagreeing with one declaring the family shared (no module) is the same
    /// isolation path as two disagreeing modules: it still picks a deterministic (here, <see langword="null"/>) module
    /// for the entry rather than failing the whole report.</summary>
    [Fact]
    public void A_declaration_naming_a_module_disagreeing_with_a_shared_declaration_still_picks_a_module_deterministically()
    {
        var section = EfSchemaReadabilitySource.Read([Declaration("Orders", "1", "Sales"), Declaration("Orders", "1", module: null)]);

        var entry = Assert.Single(section.Entries);
        Assert.Null(entry.EfModule);
        Assert.Empty(entry.ReadableVersions);
    }

    /// <summary>Bite-proof: an implementation that drops a malformed family instead of isolating it still passes every
    /// other assertion above, since an empty section and a single-entry section both contain no violation. This is the
    /// one assertion that only an isolated (not a dropped) family satisfies.</summary>
    [Fact]
    public void A_family_that_disagrees_on_the_owning_module_still_appears_beside_a_well_formed_one()
    {
        var section = EfSchemaReadabilitySource.Read(
            [Declaration("Orders", "1", "Sales"), Declaration("Orders", "1", "Billing"), Declaration("Invoices", "1")]);

        Assert.Equal(2, section.Entries.Count);
        Assert.Contains(section.Entries, entry => entry.Family == "Orders" && entry.ReadableVersions.Count == 0);
        Assert.Contains(section.Entries, entry => entry.Family == "Invoices" && entry.ReadableVersions.SequenceEqual(["1"]));
    }

    [Fact]
    public void An_unchanged_host_publishes_an_equal_report_whatever_order_its_assemblies_load_in()
    {
        ReadabilityEntry[] expected = [new("Invoices", "Sales", ["2"]), new("Orders", "Sales", ["1"])];

        Assert.Equal(expected, EfSchemaReadabilitySource.Read([Declaration("Orders", "1"), Declaration("Invoices", "2")]).Entries);
        Assert.Equal(expected, EfSchemaReadabilitySource.Read([Declaration("Invoices", "2"), Declaration("Orders", "1")]).Entries);
    }

    /// <summary>
    /// A package that carries its own copy of the persistence assembly declares its families with an attribute type
    /// that is not the host's. Matching on the host's type would skip them and look like success.
    /// </summary>
    [Fact]
    public async Task A_family_loaded_in_another_load_context_with_its_own_attribute_type_is_reported()
    {
        var family = new SyntheticFamily($"Packaged{Guid.NewGuid():N}", "Packaged", "4");
        var package = LoadPackage("Packaged", family);

        Assert.NotSame(typeof(EfSchemaFamilyAttribute), package.GetCustomAttributesData().First(attribute => attribute.AttributeType.Name == nameof(EfSchemaFamilyAttribute)).AttributeType);
        Assert.Empty(package.GetCustomAttributes<EfSchemaFamilyAttribute>());

        var entry = Assert.Single((await new EfSchemaReadabilitySource().ReadAsync()).Entries, entry => entry.Family == family.Name);
        Assert.Equal(new ReadabilityEntry(family.Name, "Packaged", ["4"]), entry);
    }

    [Fact]
    public async Task Two_loaded_generations_of_a_package_report_only_what_both_read()
    {
        var family = $"Generational{Guid.NewGuid():N}";
        LoadPackage("Generational", new SyntheticFamily(family, "Generational", "1"));
        LoadPackage("Generational", new SyntheticFamily(family, "Generational", "2"));

        var entry = Assert.Single((await new EfSchemaReadabilitySource().ReadAsync()).Entries, entry => entry.Family == family);

        Assert.Empty(entry.ReadableVersions);
    }

    public void Dispose() => _packages.ForEach(package => package.Unload());

    /// <summary>The section a host that has loaded exactly <paramref name="loaded"/> reports.</summary>
    private static ReadabilitySection Read(params Assembly[] loaded) => EfSchemaReadabilitySource.Read(EfSchemaFamilyCatalog.Discover(loaded));

    private static ReadabilityEntry[] Ordered(IEnumerable<ReadabilityEntry> entries) => [.. entries.OrderBy(entry => entry.Family, StringComparer.Ordinal)];

    private static EfSchemaFamilyDescriptor Declaration(string family, string version, string? module = "Sales") =>
        new(family, module, version, typeof(EfSchemaReadabilitySourceTests).Assembly);

    private Assembly LoadPackage(string module, SyntheticFamily family)
    {
        var package = new PackageLoadContext();
        _packages.Add(package);
        return package.Load(SyntheticSchemaFamilies.Image(module, [module], family));
    }

    private sealed class StubGate : IEfSchemaModuleGate
    {
        public string Module => Runtime;

        public EfSchemaFamilyStatus? Observe(string family) => null;

        public IReadOnlyList<EfSchemaFamilyStatus> Observe() => [];

        public Task<bool> RefreshIfOlderThanAsync(TimeSpan maxAge, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<IReadOnlyList<EfSchemaFamilyStatus>> ReadStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EfSchemaFamilyStatus>>([]);
    }
}
