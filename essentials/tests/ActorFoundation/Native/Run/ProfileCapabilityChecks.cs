using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kernel.Native.Run;

/// <summary>
/// The stores a build can open: the plain store, the store hosts use, and the private worker stores built on it. No database is opened.
/// </summary>
internal static class ProfileCapabilityChecks
{
    internal static int Run()
    {
        var failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "ok" : "FAILED")} {what}");
            if (!ok) failures++;
        }

        // Building a model and resolving services needs the provider only, so neither connection is ever opened.
        var postgres = new DbContextOptionsBuilder<KernelDb>().UseNpgsql("Host=profile-capabilities.invalid").Options;
        var sqlite = new DbContextOptionsBuilder<KernelDb>().UseSqlite("Data Source=:memory:").Options;
        var sqlServer = new DbContextOptionsBuilder<KernelDb>().UseSqlServer("Server=profile-capabilities.invalid").Options;
        var host = new RootPublicEventHost("profile-capabilities", ProtectsStarts: false);
        KernelDb Sqlite(StoreFormat format) => KernelDb.ForSqliteRootRuntime(sqlite, new SqliteAdmissionDefinitions(), format, host);

        const RootCapabilities shipped = RootProfiles.Shipped;
        const RootCapabilities multiJob = RootProfiles.SelfTimedQualification;
        (string Name, Func<KernelDb> Open, int Protocol, RootCapabilities Capabilities)[] stores =
        [
            ("plain PostgreSQL", () => new(postgres), 2, RootCapabilities.None),
            ("plain SQLite", () => new(sqlite), 2, RootCapabilities.None),
            ("shipped PostgreSQL", () => KernelDb.ForPostgresRootShipped(postgres, host), 160, shipped),
            ("shipped SQLite", () => Sqlite(StoreFormat.RootFailedDeliveryRecovery), 160, shipped),
            ("several timed jobs on PostgreSQL", () => KernelDb.ForPostgresRootMultiTimedJobQualification(postgres), 146, multiJob),
            ("several timed jobs on SQLite", () => KernelDb.ForSqliteRootMultiTimedJobQualification(sqlite, new SqliteAdmissionDefinitions()), 146, multiJob),
            ("parked timed jobs on PostgreSQL", () => KernelDb.ForPostgresParkedTimedJobsQualification(postgres, host), 147, shipped),
            ("parked timed jobs on SQLite", () => Sqlite(StoreFormat.RootParkedTimedJobsQualification), 147, shipped),
            ("worker assignments on PostgreSQL", () => KernelDb.ForPostgresWorkerAssignmentsQualification(postgres, host), 154, shipped),
            ("worker assignments on SQLite", () => Sqlite(StoreFormat.RootWorkerAssignmentsQualification), 154, shipped),
            ("worker pickup on PostgreSQL", () => KernelDb.ForPostgresWorkerPickupQualification(postgres, host), 159, shipped),
            ("worker pickup on SQLite", () => Sqlite(StoreFormat.RootWorkerPickupQualification), 159, shipped)
        ];

        Check(Enum.GetValues<RootCapabilities>().All(capability => shipped.HasFlag(capability)), "the shipped store has every root capability");
        var keys = new List<object>();
        foreach (var (name, open, protocol, capabilities) in stores)
        {
            using var db = open();
            Check(db.RequiredFormat == StoreFormat.Current with { MessageProtocol = protocol } && db.Capabilities == capabilities,
                $"{name} has protocol {protocol} and exactly its capabilities");
            Check((db.UsesRootWorkerPickup, db.UsesRootWorkerAssignments, db.UsesRootParkedTimedJobs, db.UsesRootMultiTimedJobs) ==
                (protocol == 159, protocol is 154 or 159, protocol is 147 or 154 or 159, protocol is 146 or 147 or 154 or 159), $"{name} takes only its own worker paths");
            Check(db.RootStateFamily == (capabilities == RootCapabilities.None ? new("!kernel-state/4:public-root:", false, false)
                    : capabilities == multiJob ? new("!kernel-state/13:public-root-composed:timed-jobs+stable-body:", true, true)
                    : new RootStateFamily("!kernel-state/13:public-root-composed:timed-jobs+stable-body+replies:", true, true)),
                $"{name} keeps its state prefix and terminal statuses");
            var seeds = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(StoreVersionEntity))!.GetSeedData().ToArray();
            Check(Equals(seeds.Single(row => Equals(row["Id"], StoreVersionEntity.MarkerId))["MessageProtocol"], protocol),
                $"{name} seeds the version marker it requires");

            var factory = db.GetService<IModelCacheKeyFactory>();
            var key = factory.Create(db, designTime: false);
            using var again = open();
            Check(factory is KernelModelCacheKeyFactory && Equals(key, factory.Create(again, designTime: false)) &&
                !Equals(key, factory.Create(db, designTime: true)), $"{name} has one model per use");
            keys.Add((db.Database.ProviderName, key));
        }
        Check(keys.Distinct().Count() == stores.Length, $"the {stores.Length} stores have {stores.Length} separate models");

        // Each root read refuses an unsupported store before it sends any SQL (#6350).
        using var shippedPostgres = KernelDb.ForPostgresRootShipped(postgres, host);
        using var runtimeSqlite = Sqlite(StoreFormat.RootFailedDeliveryRecovery);
        using var dispatchedPostgres = KernelDb.ForPostgresRootShipped(postgres, host, "worker");
        using var dispatchedSqlite = KernelDb.ForSqliteRootRuntime(sqlite, new SqliteAdmissionDefinitions(), publicEventHost: host, workerTenant: "worker");
        foreach (var (direct, dispatched) in new[] { (shippedPostgres, dispatchedPostgres), (runtimeSqlite, dispatchedSqlite) })
            Check(dispatched.RequiredFormat == direct.RequiredFormat && dispatched.UsesMigrations && direct.UsesMigrations &&
                dispatched.UsesRootWorkerPickup && dispatched.UsesRootWorkerAssignments && dispatched.UsesRootParkedTimedJobs &&
                dispatched.UsesRootMultiTimedJobs && ReferenceEquals(dispatched.Model, direct.Model),
                "the dispatched owner and direct actor host share a migrated model and format");
        using var installSqlite = KernelDb.ForSqliteRootShipped(sqlite);
        using var plainSqlite = new KernelDb(sqlite);
        using var plainSqlServer = new KernelDb(sqlServer);
        Check(RootCheckpointStatements.For(shippedPostgres) is PostgresRootCheckpointStatements &&
            RootCheckpointStatements.For(runtimeSqlite) is SqliteRootCheckpointStatements, "root reads take the statements of their engine");
        const string staged = "The staged SQLite context is available for install verification and ingress only.";
        const string noRuntime = "Root reads require the SQLite root runtime.";
        Check(Refusal(installSqlite) == (staged, staged) && Refusal(plainSqlite) == (noRuntime, noRuntime),
            "a SQLite store without the root runtime is refused a root read");
        Check(Refusal(plainSqlServer) == ("Root checkpoints have no statements for this database engine.",
            "The root worker has no statements for this database engine."), "another engine is refused a root read");
        return failures == 0 ? 0 : 1;
    }

    private static (string? Read, string? Load) Refusal(KernelDb db)
    {
        return (Message(() => EfStore.ReadFirstRootImageAsync(db, "tenant", "reference", CancellationToken.None)),
            Message(() => new EfStore(() => db, postgres: false)
                .LoadPinnedPostgresWorkerRootsAsync(db, new EfStore.WorkerRoots(null, []), ["actor"], CancellationToken.None)));

        static string? Message(Func<Task> read)
        {
            try { read().GetAwaiter().GetResult(); }
            catch (NotSupportedException error) { return error.Message; }
            return null;
        }
    }
}
