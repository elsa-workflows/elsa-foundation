using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PublicWorkflow = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

// S1 (#4229): every generated-root profile is one KernelDb with a capability set. No database is opened.
internal static class ProfileCapabilityChecks
{
    // Each root read refuses an unsupported store before it sends any SQL, so neither call opens a database.
    private static Exception? ReadRefusal(KernelDb db)
    {
        try
        {
            EfStore.ReadFirstRootImageAsync(db, "tenant", "reference", CancellationToken.None).GetAwaiter().GetResult();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    private static Exception? LoadRefusal(KernelDb db)
    {
        try
        {
            new EfStore(() => db, postgres: false)
                .LoadPinnedPostgresWorkerRootsAsync(db, new EfStore.WorkerRoots(null, []), ["actor"], CancellationToken.None)
                .GetAwaiter().GetResult();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    internal static int Run()
    {
        // A connection string that is never opened: building a model and resolving services needs the provider only.
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql("Host=profile-capabilities.invalid").Options;
        const RootCapabilities shippedCapabilities =
            RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody | RootCapabilities.TerminalSelection | RootCapabilities.Retirement | RootCapabilities.TerminateThenDelete | RootCapabilities.Retention | RootCapabilities.OperatorReplies |
            RootCapabilities.JobProtocol | RootCapabilities.TimedJobSettlement | RootCapabilities.TimedJobPreview | RootCapabilities.ReplyProtocol |
            RootCapabilities.ParkOpening | RootCapabilities.ParkInspection | RootCapabilities.ParkArrivals | RootCapabilities.ParkRecovery |
            RootCapabilities.SelfProtocol | RootCapabilities.Timers | RootCapabilities.TimerRearm | RootCapabilities.DueBacklog | RootCapabilities.TerminalOutput |
            RootCapabilities.Children | RootCapabilities.SequencedJournal | RootCapabilities.LiveEventWaits | RootCapabilities.RetentionPolicy |
            RootCapabilities.Playback | RootCapabilities.PlaybackDescendants | RootCapabilities.ScheduleInventory |
            RootCapabilities.ScheduleSettlement | RootCapabilities.ScheduleControls | RootCapabilities.ScheduleLineage | RootCapabilities.PreparedStarts |
            RootCapabilities.AuthoredEvents | RootCapabilities.EventStarts | RootCapabilities.EventStartReceipts |
            RootCapabilities.EventStartScan | RootCapabilities.InlinePromotion | RootCapabilities.KeyedStarts |
            RootCapabilities.PublicEventStarts | RootCapabilities.PublicEventHost | RootCapabilities.PagedPublicEvents |
            RootCapabilities.DirectTestRuns | RootCapabilities.HeldEphemeralRequestTestRuns |
            RootCapabilities.RetainedRootResponse | RootCapabilities.AuthoredStandaloneEvents | RootCapabilities.PreparedWaitDelivery |
            RootCapabilities.UserTaskWaits | RootCapabilities.AssignmentCapture;
        // Each factory and the closed set its old subclass chain implied, written out so that no edit widens a profile silently.
        (string Name, Func<KernelDb> Open, StoreFormat Format, RootCapabilities Expected)[] profiles =
        [
            ("ordinary", () => new KernelDb(options), StoreFormat.Current,
                RootCapabilities.None),
            ("root-self", () => KernelDb.ForPostgresRootSelf(options), StoreFormat.RootSelf,
                RootCapabilities.SelfProtocol),
            ("root-timers", () => KernelDb.ForPostgresRootTimers(options), StoreFormat.RootTimers,
                RootCapabilities.SelfProtocol | RootCapabilities.Timers),
            ("root-operators", () => KernelDb.ForPostgresRootOperators(options), StoreFormat.RootOperators,
                RootCapabilities.OperatorProtocol),
            ("root-jobs", () => KernelDb.ForPostgresRootJobs(options), StoreFormat.RootJobs,
                RootCapabilities.JobProtocol | RootCapabilities.JobPreview),
            ("root-timed-job-issuance", () => KernelDb.ForPostgresRootTimedJobIssuance(options), StoreFormat.RootTimedJobIssuance,
                RootCapabilities.JobProtocol | RootCapabilities.TimedJobIssuance),
            ("root-values", () => KernelDb.ForPostgresRootValues(options), StoreFormat.RootValues,
                RootCapabilities.ValueProtocol),
            ("root-timed-job-settlement", () => KernelDb.ForPostgresRootTimedJobSettlement(options), StoreFormat.RootTimedJobSettlement,
                RootCapabilities.JobProtocol | RootCapabilities.TimedJobSettlement),
            ("root-replies", () => KernelDb.ForPostgresRootReplies(options), StoreFormat.RootReplies,
                RootCapabilities.ReplyProtocol),
            ("root-terminations", () => KernelDb.ForPostgresRootTerminations(options), StoreFormat.RootTerminations,
                RootCapabilities.OperatorProtocol | RootCapabilities.Termination),
            ("root-stable-body", () => KernelDb.ForPostgresRootStableBody(options), StoreFormat.RootStableBody,
                RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody),
            ("root-terminal-selection", () => KernelDb.ForPostgresRootTerminalSelection(options), StoreFormat.RootTerminalSelection,
                RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody | RootCapabilities.TerminalSelection),
            ("root-retirement", () => KernelDb.ForPostgresRootRetirement(options), StoreFormat.RootRetirement,
                RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody | RootCapabilities.TerminalSelection | RootCapabilities.Retirement),
            ("root-terminate-then-delete", () => KernelDb.ForPostgresRootTerminateThenDelete(options), StoreFormat.RootTerminateThenDelete,
                RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody | RootCapabilities.TerminalSelection | RootCapabilities.Retirement | RootCapabilities.TerminateThenDelete),
            ("root-retention", () => KernelDb.ForPostgresRootRetention(options), StoreFormat.RootRetention,
                RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody | RootCapabilities.TerminalSelection | RootCapabilities.Retirement | RootCapabilities.TerminateThenDelete | RootCapabilities.Retention),
            ("root-operator-replies", () => KernelDb.ForPostgresRootOperatorReplies(options), StoreFormat.RootOperatorReplies,
                RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody | RootCapabilities.TerminalSelection | RootCapabilities.Retirement | RootCapabilities.TerminateThenDelete | RootCapabilities.Retention | RootCapabilities.OperatorReplies),
            ("root-timed-job-preview", () => KernelDb.ForPostgresRootTimedJobPreview(options), StoreFormat.RootTimedJobPreview,
                RootCapabilities.JobProtocol | RootCapabilities.TimedJobSettlement | RootCapabilities.TimedJobPreview),
            ("root-park-opening", () => KernelDb.ForPostgresRootParkOpening(options), StoreFormat.RootParkOpening,
                RootCapabilities.ParkOpening),
            ("root-park-inspection", () => KernelDb.ForPostgresRootParkInspection(options), StoreFormat.RootParkInspection,
                RootCapabilities.ParkOpening | RootCapabilities.ParkInspection),
            ("root-park-arrivals", () => KernelDb.ForPostgresRootParkArrivals(options), StoreFormat.RootParkArrivals,
                RootCapabilities.ParkOpening | RootCapabilities.ParkInspection | RootCapabilities.ParkArrivals),
            ("root-park-recovery", () => KernelDb.ForPostgresRootParkRecovery(options), StoreFormat.RootParkRecovery,
                RootCapabilities.ParkOpening | RootCapabilities.ParkInspection | RootCapabilities.ParkArrivals | RootCapabilities.ParkRecovery | RootCapabilities.OperatorProtocol),
            ("root-shipped", () => KernelDb.ForPostgresRootShipped(options), StoreFormat.RootShipped, shippedCapabilities),
            ("root-failed-delivery-recovery", () => KernelDb.ForPostgresFailedDeliveryRecovery(options),
                StoreFormat.RootFailedDeliveryRecovery, shippedCapabilities | RootCapabilities.FailedDeliveryRecovery | RootCapabilities.ProtectedPublicEventStarts)
        ];
        // The true accessors of each profile, taken from the pre-refactor subclass chains (UsesRootTimers is new),
        // so that a property bound to the wrong capability fails even when the capability set is right.
        var accessors = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ordinary"] = ["SupportsCorePreview", "SupportsRootWorkflowHistory"],
            ["root-self"] = ["SupportsRootWorkflowHistory", "UsesRootSelfProtocol"],
            ["root-timers"] = ["SupportsRootWorkflowHistory", "UsesRootSelfProtocol", "UsesRootTimers"],
            ["root-operators"] = ["SupportsRootWorkflowHistory", "UsesRootOperatorProtocol"],
            ["root-jobs"] = ["SupportsCorePreview", "SupportsRootWorkflowHistory", "UsesRootJobPreview", "UsesRootJobProtocol"],
            ["root-timed-job-issuance"] = ["SupportsRootWorkflowHistory", "UsesRootJobProtocol", "UsesRootTimedJobIssuance"],
            ["root-values"] = ["SupportsRootWorkflowHistory", "UsesRootValueProtocol"],
            ["root-timed-job-settlement"] = ["SupportsRootWorkflowHistory", "UsesRootJobProtocol", "UsesRootTimedJobSettlement"],
            ["root-replies"] = ["SupportsRootWorkflowHistory", "UsesRootReplyProtocol"],
            ["root-terminations"] = ["SupportsRootWorkflowHistory", "UsesRootOperatorProtocol", "UsesRootTermination"],
            ["root-stable-body"] = ["SupportsRootWorkflowHistory", "UsesRootOperatorProtocol", "UsesRootStableBody", "UsesRootTermination"],
            ["root-terminal-selection"] = ["UsesRootOperatorProtocol", "UsesRootStableBody", "UsesRootTerminalSelection", "UsesRootTermination"],
            ["root-retirement"] = ["RequiresPinnedRootNamespace", "UsesRootOperatorProtocol", "UsesRootRetirement", "UsesRootStableBody", "UsesRootTerminalSelection", "UsesRootTermination"],
            ["root-terminate-then-delete"] = ["RequiresPinnedRootNamespace", "UsesRootOperatorProtocol", "UsesRootRetirement", "UsesRootStableBody", "UsesRootTerminalSelection", "UsesRootTerminateThenDelete", "UsesRootTermination"],
            ["root-retention"] = ["RequiresPinnedRootNamespace", "UsesRootOperatorProtocol", "UsesRootRetention", "UsesRootRetirement", "UsesRootStableBody", "UsesRootTerminalSelection", "UsesRootTerminateThenDelete", "UsesRootTermination"],
            ["root-operator-replies"] = ["RequiresPinnedRootNamespace", "UsesRootOperatorProtocol", "UsesRootOperatorReplies", "UsesRootRetention", "UsesRootRetirement", "UsesRootStableBody", "UsesRootTerminalSelection", "UsesRootTerminateThenDelete", "UsesRootTermination"],
            ["root-timed-job-preview"] = ["SupportsCorePreview", "SupportsRootWorkflowHistory", "UsesRootJobProtocol", "UsesRootTimedJobPreview", "UsesRootTimedJobSettlement"],
            ["root-park-opening"] = ["RequiresPinnedRootNamespace", "SupportsRootWorkflowHistory", "UsesRootParkOpening"],
            ["root-park-inspection"] = ["RequiresPinnedRootNamespace", "SupportsRootWorkflowHistory", "UsesRootParkInspection", "UsesRootParkOpening"],
            ["root-park-arrivals"] = ["RequiresPinnedRootNamespace", "SupportsRootWorkflowHistory", "UsesRootParkArrivals", "UsesRootParkInspection", "UsesRootParkOpening"],
            ["root-park-recovery"] = ["RequiresPinnedRootNamespace", "SupportsRootWorkflowHistory", "UsesRootOperatorProtocol", "UsesRootParkArrivals", "UsesRootParkInspection", "UsesRootParkOpening", "UsesRootParkRecovery"],
            ["root-shipped"] = ["RequiresPinnedRootNamespace", "SupportsCorePreview", "SupportsRootWorkflowHistory",
                "UsesAuthoredStandaloneEvents", "UsesPreparedWaitDelivery", "UsesRetainedRootResponse",
                "UsesRootAssignmentCapture", "UsesRootAttachedTestRuns", "UsesRootAuthoredEvents", "UsesRootChildren", "UsesRootComposedParkRecovery",
                "UsesRootDirectTestRuns", "UsesRootDueBacklog", "UsesRootEphemeralTestRuns", "UsesRootEventStartReceipts", "UsesRootEventStartScan", "UsesRootEventStarts",
                "UsesRootHeldEphemeralRequestTestRuns", "UsesRootInlinePromotion", "UsesRootJobProtocol", "UsesRootKeyedStarts", "UsesRootLiveEventWaits",
                "UsesRootOperatorProtocol", "UsesRootOperatorReplies", "UsesRootPagedPublicEvents", "UsesRootParkArrivals", "UsesRootParkInspection", "UsesRootParkOpening",
                "UsesRootParkRecovery", "UsesRootParkedOperators", "UsesRootPlayback", "UsesRootPlaybackDescendants", "UsesRootPreparedStarts",
                "UsesRootPrivateParkInputs", "UsesRootPublicEventHost", "UsesRootPublicEventStarts", "UsesRootReplyProtocol", "UsesRootRetention", "UsesRootRetentionPolicy", "UsesRootRetirement",
                "UsesRootScheduleControls", "UsesRootScheduleInventory", "UsesRootScheduleLineage", "UsesRootScheduleSettlement",
                "UsesRootSelfProtocol", "UsesRootSequencedJournal", "UsesRootStableBody", "UsesRootTerminalOutput", "UsesRootTerminalSelection", "UsesRootTerminateThenDelete", "UsesRootTermination",
                "UsesRootTimedJobPreview", "UsesRootTimedJobSettlement", "UsesRootTimerRearm", "UsesRootTimers"],
        };
        accessors["root-failed-delivery-recovery"] = accessors["root-shipped"].Append("UsesFailedDeliveryRecovery").Append("UsesProtectedPublicEventStarts")
            .Order(StringComparer.Ordinal).ToArray();
        // S3: each profile's root state family, the prefix bytes written before S3 and the statuses besides Finished that end it.
        const string family = "!kernel-state/";
        var families = new Dictionary<string, (string Prefix, bool Cancelled, bool Faulted)>(StringComparer.Ordinal)
        {
            ["ordinary"] = (family + "4:public-root:", false, false),
            ["root-self"] = (family + "4:public-root:", false, false),
            ["root-timers"] = (family + "4:public-root:", false, false),
            ["root-operators"] = (family + "4:public-root:", false, false),
            ["root-jobs"] = (family + "4:public-root:", false, false),
            ["root-timed-job-issuance"] = (family + "4:public-root:", false, false),
            ["root-values"] = (family + "5:public-root-values:", false, false),
            ["root-timed-job-settlement"] = (family + "6:public-root-timed-jobs:", false, true),
            ["root-replies"] = (family + "7:public-root-replies:", false, false),
            ["root-terminations"] = (family + "11:public-root-termination:", true, false),
            ["root-stable-body"] = (family + "12:public-root-stable-body:", true, false),
            ["root-terminal-selection"] = (family + "12:public-root-stable-body:", true, false),
            ["root-retirement"] = (family + "12:public-root-stable-body:", true, false),
            ["root-terminate-then-delete"] = (family + "12:public-root-stable-body:", true, false),
            ["root-retention"] = (family + "12:public-root-stable-body:", true, false),
            ["root-operator-replies"] = (family + "12:public-root-stable-body:", true, false),
            ["root-timed-job-preview"] = (family + "6:public-root-timed-jobs:", false, true),
            ["root-park-opening"] = (family + "4:public-root:", false, false),
            ["root-park-inspection"] = (family + "4:public-root:", false, false),
            ["root-park-arrivals"] = (family + "4:public-root:", false, false),
            ["root-park-recovery"] = (family + "4:public-root:", false, false),
            ["root-shipped"] = (family + "13:public-root-composed:timed-jobs+stable-body+replies:", true, true),
        };
        families["root-failed-delivery-recovery"] = families["root-shipped"];
        var flags = typeof(KernelDb).GetProperties(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(p => p.PropertyType == typeof(bool) && (p.Name.StartsWith("Uses", StringComparison.Ordinal) ||
                p.Name.StartsWith("Supports", StringComparison.Ordinal) || p.Name.StartsWith("Requires", StringComparison.Ordinal)))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        var failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "ok" : "FAILED")} {what}");
            if (!ok) failures++;
        }
        var keys = new List<(string Name, object Key)>();
        foreach (var (name, open, format, expected) in profiles)
        {
            using var db = open();
            var set = flags.Where(p => (bool)p.GetValue(db)!).Select(p => p.Name);
            var model = db.GetService<IDesignTimeModel>().Model;
            var seeds = model.FindEntityType(typeof(StoreVersionEntity))!.GetSeedData().ToArray();
            var marker = seeds.Single(row => Equals(row["Id"], StoreVersionEntity.MarkerId))["MessageProtocol"];
            var shipped = format == StoreFormat.RootShipped || format == StoreFormat.RootFailedDeliveryRecovery;
            Check(seeds.Length == (shipped ? 2 : 1) &&
                seeds.Any(row => Equals(row["Id"], StoreDefinitionsRevision.MarkerId)) == shipped,
                $"{name} seeds exactly the markers it requires");
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(model.ToDebugString(MetadataDebugStringOptions.LongDefault))))[..16];
            Console.WriteLine($"profile {name} protocol={db.RequiredFormat.MessageProtocol} marker={marker} timers={db.UsesRootTimers} model={fingerprint} uses=[{string.Join(",", set)}]");
            Check(db.GetType() == typeof(KernelDb), $"{name} is a plain KernelDb");
            Check(db.RequiredFormat == format, $"{name} carries format {format.MessageProtocol}");
            Check(db.Capabilities == expected, $"{name} carries exactly {expected}");
            Check(RootProfiles.Formats[format] == expected, $"{name} mapping for protocol {format.MessageProtocol} is {expected}");
            Check(Equals(marker, format.MessageProtocol), $"{name} model seeds marker protocol {format.MessageProtocol}");
            Check(db.UsesRootTimers == (format == StoreFormat.RootTimers || shipped), $"{name} timer selection matches its format");
            Check(set.SequenceEqual(accessors[name]), $"{name} turns on exactly [{string.Join(",", accessors[name])}]");
            var (prefix, cancelled, faulted) = families[name];
            Check(db.RootStateFamily == new RootStateFamily(prefix, cancelled, faulted),
                $"{name} keeps state family {prefix} (Cancelled ends={cancelled}, Faulted ends={faulted})");
            var factory = db.GetService<IModelCacheKeyFactory>();
            Check(factory is KernelModelCacheKeyFactory, $"{name} resolves the kernel model cache key factory");
            var key = factory.Create(db, designTime: false);
            using (var again = open()) Check(Equals(key, factory.Create(again, designTime: false)), $"{name} gets the same cache key twice");
            Check(!Equals(key, factory.Create(db, designTime: true)), $"{name} design-time and runtime cache keys differ");
            keys.Add((name, key));
        }
        Check(RootProfiles.Formats.Count == profiles.Length, $"the mapping has {profiles.Length} formats, one per factory");
        Check(accessors.Count == profiles.Length, $"every profile has its expected accessors");
        Check(families.Count == profiles.Length, "every profile has its expected state family");
        var mapped = RootProfiles.Formats.Values.Aggregate(RootCapabilities.None, (all, next) => all | next);
        using var backlog = KernelDb.ForRootDueBacklogQualification(options);
        Check(backlog.RequiredFormat == StoreFormat.RootDueBacklogQualification && backlog.UsesRootDueBacklog &&
            backlog.Capabilities == (RootProfiles.ParkRecoveryComposition | RootCapabilities.DueBacklog) &&
            !RootProfiles.Formats.ContainsKey(backlog.RequiredFormat),
            "the earlier private pressure format retains its original capabilities");
        using var children = KernelDb.ForPostgresRootChildrenQualification(options);
        Check(children.RequiredFormat == StoreFormat.PostgresRootChildrenQualification &&
            children.RequiredFormat is { StoreSchema: 3, MessageProtocol: 111, JournalCodec: 1 } &&
            StoreDefinitionsRevision.Seed(children) is { StoreSchema: 1, MessageProtocol: 10 } && DefinitionsCodec(children) &&
            children.UsesRootChildren && !children.UsesRootDueBacklog &&
            children.Capabilities == (RootProfiles.TimerRearmQualification | RootCapabilities.Children) &&
            !RootProfiles.Formats.ContainsKey(children.RequiredFormat),
            "the private PostgreSQL child profile keeps its full format, definition and capability sets");
        var sqliteOptions = new DbContextOptionsBuilder<KernelDb>().UseSqlite("Data Source=:memory:").Options;
        var parkedHost = new RootPublicEventHost("parked-job-qualification", false);
        using var parkedPostgres = KernelDb.ForPostgresParkedTimedJobsQualification(options, parkedHost);
        using var parkedSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootParkedTimedJobsQualification, parkedHost);
        using var productionJobs = KernelDb.ForPostgresFailedDeliveryRecovery(options);
        using var existingMultiJobQualification = KernelDb.ForPostgresRootMultiTimedJobQualification(options);
        Check(parkedPostgres.RequiredFormat == StoreFormat.RootParkedTimedJobsQualification &&
              parkedSqlite.RequiredFormat == parkedPostgres.RequiredFormat &&
              parkedPostgres.RequiredFormat.MessageProtocol == 147 &&
              !RootProfiles.Formats.ContainsKey(parkedPostgres.RequiredFormat) &&
              parkedPostgres.Capabilities == productionJobs.Capabilities && parkedSqlite.Capabilities == productionJobs.Capabilities &&
              parkedPostgres.UsesRootParkedTimedJobs && parkedPostgres.UsesRootMultiTimedJobs &&
              parkedSqlite.UsesRootParkedTimedJobs && parkedSqlite.UsesRootMultiTimedJobs &&
              StoreDefinitionsRevision.Seed(parkedPostgres) is { MessageProtocol: 40 } && DefinitionsCodec(parkedPostgres) &&
              StoreDefinitionsRevision.Seed(parkedSqlite) is { MessageProtocol: 43 } && DefinitionsCodec(parkedSqlite),
            "parked timed-job exchange has a separate opt-in profile and provider definitions");
        Check(productionJobs.RequiredFormat.MessageProtocol == 42 &&
              !productionJobs.UsesRootParkedTimedJobs && !productionJobs.UsesRootMultiTimedJobs &&
              existingMultiJobQualification.RequiredFormat.MessageProtocol == 146 &&
              existingMultiJobQualification.UsesRootMultiTimedJobs && !existingMultiJobQualification.UsesRootParkedTimedJobs,
            "the prior production and multi-job profiles retain their own job capabilities");
        using var sqliteBacklog = KernelDb.ForRootDueBacklogQualification(sqliteOptions, new SqliteAdmissionDefinitions());
        Check(StoreDefinitionsRevision.Seed(backlog) is { StoreSchema: 1, MessageProtocol: 5 } && DefinitionsCodec(backlog) &&
              StoreDefinitionsRevision.Seed(sqliteBacklog) is { StoreSchema: 2, MessageProtocol: 10 } && DefinitionsCodec(sqliteBacklog),
            "the due-backlog qualification retains its installed PostgreSQL and SQLite definitions");
        using var terminalOutput = KernelDb.ForRootTerminalOutputQualification(options);
        Check(terminalOutput.RequiredFormat == new StoreFormat(3, 112, 1) && terminalOutput.UsesRootTerminalOutput &&
            terminalOutput.Capabilities == (RootCapabilities.OperatorProtocol | RootCapabilities.Termination | RootCapabilities.StableBody |
                RootCapabilities.TerminalSelection | RootCapabilities.Retirement | RootCapabilities.TerminateThenDelete | RootCapabilities.Retention |
                RootCapabilities.OperatorReplies | RootCapabilities.JobProtocol | RootCapabilities.TimedJobSettlement | RootCapabilities.TimedJobPreview |
                RootCapabilities.ReplyProtocol | RootCapabilities.ParkOpening | RootCapabilities.ParkInspection | RootCapabilities.ParkArrivals |
                RootCapabilities.ParkRecovery | RootCapabilities.TerminalOutput) &&
            RootProfiles.MissingPrerequisites(terminalOutput.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(terminalOutput.RequiredFormat),
            "protocol 112 retains its original private terminal-output capabilities");
        using var sqliteTerminalOutput = KernelDb.ForRootTerminalOutputQualification(sqliteOptions, sqliteShippedInstall: true);
        Check(StoreDefinitionsRevision.Seed(terminalOutput) is { StoreSchema: 1, MessageProtocol: 6 } && DefinitionsCodec(terminalOutput) &&
            StoreDefinitionsRevision.Seed(sqliteTerminalOutput) is { StoreSchema: 2, MessageProtocol: 10 } && DefinitionsCodec(sqliteTerminalOutput),
            "protocol 112 retains its original PostgreSQL and SQLite definition stamps");
        using var s6TerminalOutput = KernelDb.ForRootTerminalOutputQualification(options, format: StoreFormat.RootS6TerminalOutputQualification);
        using var sqliteS6TerminalOutput = KernelDb.ForRootTerminalOutputQualification(sqliteOptions, sqliteShippedInstall: true,
            format: StoreFormat.RootS6TerminalOutputQualification);
        Check(s6TerminalOutput.RequiredFormat == new StoreFormat(3, 113, 1) &&
            s6TerminalOutput.Capabilities == (terminalOutput.Capabilities | RootCapabilities.Timers | RootCapabilities.SelfProtocol | RootCapabilities.TimerRearm) &&
            RootProfiles.MissingPrerequisites(s6TerminalOutput.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(s6TerminalOutput.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(s6TerminalOutput) is { StoreSchema: 1, MessageProtocol: 7 } && DefinitionsCodec(s6TerminalOutput) &&
            StoreDefinitionsRevision.Seed(sqliteS6TerminalOutput) is { StoreSchema: 2, MessageProtocol: 11 } && DefinitionsCodec(sqliteS6TerminalOutput),
            "protocol 113 qualifies terminal output alongside the S6 timers with separate definition stamps");
        using var sharedPostgres = KernelDb.ForPostgresRootShipped(options);
        using var sharedSqlite = KernelDb.ForSqliteRootShipped(sqliteOptions);
        Check(sharedPostgres.RequiredFormat == StoreFormat.RootShipped && sharedSqlite.RequiredFormat == sharedPostgres.RequiredFormat &&
            sharedPostgres.Capabilities == (s6TerminalOutput.Capabilities | RootCapabilities.DueBacklog | RootCapabilities.Children |
                RootCapabilities.SequencedJournal | RootCapabilities.LiveEventWaits | RootCapabilities.RetentionPolicy |
                RootCapabilities.Playback | RootCapabilities.PlaybackDescendants | RootCapabilities.ScheduleInventory |
                RootCapabilities.ScheduleSettlement | RootCapabilities.ScheduleControls | RootCapabilities.ScheduleLineage | RootCapabilities.PreparedStarts |
                RootCapabilities.AuthoredEvents | RootCapabilities.EventStarts | RootCapabilities.EventStartReceipts |
                RootCapabilities.EventStartScan | RootCapabilities.InlinePromotion | RootCapabilities.KeyedStarts |
                RootCapabilities.PublicEventStarts | RootCapabilities.PublicEventHost | RootCapabilities.PagedPublicEvents |
                RootCapabilities.DirectTestRuns | RootCapabilities.HeldEphemeralRequestTestRuns |
                RootCapabilities.RetainedRootResponse | RootCapabilities.AuthoredStandaloneEvents | RootCapabilities.PreparedWaitDelivery |
                RootCapabilities.UserTaskWaits | RootCapabilities.AssignmentCapture) &&
            sharedSqlite.Capabilities == sharedPostgres.Capabilities &&
            sharedPostgres.UsesRootEphemeralTestRuns && sharedSqlite.UsesRootEphemeralTestRuns &&
            sharedPostgres.UsesRootAttachedTestRuns && sharedSqlite.UsesRootAttachedTestRuns &&
            sharedPostgres.UsesRootHeldEphemeralRequestTestRuns && sharedSqlite.UsesRootHeldEphemeralRequestTestRuns &&
            sharedPostgres.AllowsDisabledAuthoredStandaloneEvents && sharedSqlite.AllowsDisabledAuthoredStandaloneEvents &&
            StoreDefinitionsRevision.Seed(sharedPostgres) is { StoreSchema: 1, MessageProtocol: 38 } && DefinitionsCodec(sharedPostgres) &&
            StoreDefinitionsRevision.Seed(sharedSqlite) is { StoreSchema: 2, MessageProtocol: 41 } && DefinitionsCodec(sharedSqlite),
            "the shared shipped format carries protected standalone sources with optional publisher authority and distinct provider definitions");
        using var recoveryPostgres = KernelDb.ForPostgresFailedDeliveryRecovery(options);
        using var recoverySqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootFailedDeliveryRecovery);
        Check(recoverySqlite.Capabilities == recoveryPostgres.Capabilities &&
            recoveryPostgres.UsesRootAssignmentCapture && recoverySqlite.UsesRootAssignmentCapture &&
            recoveryPostgres.UsesFailedDeliveryRecovery && recoverySqlite.UsesFailedDeliveryRecovery &&
            !sharedPostgres.UsesFailedDeliveryRecovery && !sharedSqlite.UsesFailedDeliveryRecovery &&
            recoveryPostgres.RequiredFormat == (StoreFormat.Current with { MessageProtocol = 42 }) &&
            recoverySqlite.RequiredFormat == recoveryPostgres.RequiredFormat &&
            !RootProfiles.Formats.ContainsKey(StoreFormat.Current with { MessageProtocol = 41 }) &&
            recoveryPostgres.UsesProtectedPublicEventStarts && recoverySqlite.UsesProtectedPublicEventStarts &&
            !sharedPostgres.UsesProtectedPublicEventStarts && !sharedSqlite.UsesProtectedPublicEventStarts &&
            StoreDefinitionsRevision.Seed(recoveryPostgres) is { StoreSchema: 1, MessageProtocol: 39 } && DefinitionsCodec(recoveryPostgres) &&
            StoreDefinitionsRevision.Seed(recoverySqlite) is { StoreSchema: 2, MessageProtocol: 42 } && DefinitionsCodec(recoverySqlite),
            "protocol 42 adds protected public Event starts without changing either provider's definition stamp");
        // Root reads (#6350): PostgreSQL and the SQLite root runtime have statements; every other store is refused before any SQL.
        using var readSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions());
        using var plainSqlite = new KernelDb(sqliteOptions);
        using var sqlServer = new KernelDb(new DbContextOptionsBuilder<KernelDb>().UseSqlServer("Server=profile-capabilities.invalid").Options);
        Check(RootCheckpointStatements.For(sharedPostgres) is PostgresRootCheckpointStatements &&
            readSqlite.UsesSqliteRootRuntime && RootCheckpointStatements.For(readSqlite) is SqliteRootCheckpointStatements,
            "root reads take the PostgreSQL and SQLite root runtime statements");
        Check(sharedSqlite.UsesSqliteShippedInstall && !sharedSqlite.UsesSqliteRootRuntime &&
            ReadRefusal(sharedSqlite) is NotSupportedException { Message: "The staged SQLite context is available for install verification and ingress only." } &&
            LoadRefusal(sharedSqlite) is NotSupportedException { Message: "The staged SQLite context is available for install verification and ingress only." } &&
            ReadRefusal(plainSqlite) is NotSupportedException { Message: "Root reads require the SQLite root runtime." } &&
            LoadRefusal(plainSqlite) is NotSupportedException { Message: "Root reads require the SQLite root runtime." },
            "a SQLite store without the root runtime is refused a root read");
        Check(ReadRefusal(sqlServer) is NotSupportedException { Message: "Root checkpoints have no statements for this database engine." } &&
            LoadRefusal(sqlServer) is NotSupportedException { Message: "The root worker has no statements for this database engine." },
            "another engine is refused a root read");
        using var sequencedPostgres = KernelDb.ForPostgresRootSequencedJournalQualification(options);
        using var sequencedSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootSequencedJournalQualification);
        Check(sequencedPostgres.RequiredFormat == new StoreFormat(3, 115, 1) &&
            sequencedSqlite.RequiredFormat == sequencedPostgres.RequiredFormat &&
            sequencedPostgres.Capabilities == (s6TerminalOutput.Capabilities | RootCapabilities.DueBacklog | RootCapabilities.SequencedJournal) &&
            sequencedSqlite.Capabilities == sequencedPostgres.Capabilities &&
            sequencedPostgres.UsesRootSequencedJournal && sequencedSqlite.UsesRootSequencedJournal &&
            RootProfiles.MissingPrerequisites(sequencedPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(sequencedPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(sequencedPostgres) is { StoreSchema: 1, MessageProtocol: 10 } && DefinitionsCodec(sequencedPostgres) &&
            StoreDefinitionsRevision.Seed(sequencedSqlite) is { StoreSchema: 2, MessageProtocol: 14 } && DefinitionsCodec(sequencedSqlite),
            "protocol 115 privately retains the protocol-29 capabilities and distinct PostgreSQL and SQLite journal definitions");
        using var liveEventsPostgres = KernelDb.ForPostgresRootLiveEventQualification(options);
        using var liveEventsSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootLiveEventQualification);
        Check(liveEventsPostgres.RequiredFormat != StoreFormat.RootShipped && liveEventsSqlite.RequiredFormat == liveEventsPostgres.RequiredFormat &&
            liveEventsPostgres.Capabilities == (sequencedPostgres.Capabilities | RootCapabilities.Children | RootCapabilities.LiveEventWaits) &&
            liveEventsSqlite.Capabilities == liveEventsPostgres.Capabilities &&
            StoreDefinitionsRevision.Seed(liveEventsPostgres) is { StoreSchema: 1, MessageProtocol: 11 } && DefinitionsCodec(liveEventsPostgres) &&
            StoreDefinitionsRevision.Seed(liveEventsSqlite) is { StoreSchema: 2, MessageProtocol: 14 } && DefinitionsCodec(liveEventsSqlite) &&
            RootProfiles.MissingPrerequisites(liveEventsPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(liveEventsPostgres.RequiredFormat),
            "the private live-event profile retains its isolated format and the qualified capability set");
        using var playbackPostgres = KernelDb.ForPostgresRootPlaybackQualification(options);
        using var playbackSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootPlaybackQualification);
        Check(playbackPostgres.RequiredFormat == new StoreFormat(3, 116, 1) && playbackSqlite.RequiredFormat == playbackPostgres.RequiredFormat &&
            playbackPostgres.Capabilities == (sequencedPostgres.Capabilities | RootCapabilities.Children | RootCapabilities.Playback) &&
            playbackSqlite.Capabilities == playbackPostgres.Capabilities &&
            !playbackPostgres.UsesRootLiveEventWaits && !playbackSqlite.UsesRootLiveEventWaits &&
            !playbackPostgres.UsesRootPlaybackDescendants && !playbackSqlite.UsesRootPlaybackDescendants &&
            RootProfiles.MissingPrerequisites(playbackPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(playbackPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(playbackPostgres) is { StoreSchema: 1, MessageProtocol: 12 } && DefinitionsCodec(playbackPostgres) &&
            StoreDefinitionsRevision.Seed(playbackSqlite) is { StoreSchema: 2, MessageProtocol: 15 } && DefinitionsCodec(playbackSqlite),
            "private playback retains exactly protocol 31 plus indexed occurrences and its own provider definitions");
        using var descendantsPostgres = KernelDb.ForPostgresRootPlaybackDescendantsQualification(options);
        using var descendantsSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootPlaybackDescendantsQualification);
        Check(descendantsPostgres.RequiredFormat == new StoreFormat(3, 118, 1) && descendantsSqlite.RequiredFormat == descendantsPostgres.RequiredFormat &&
            descendantsPostgres.Capabilities == (playbackPostgres.Capabilities | RootCapabilities.LiveEventWaits |
                RootCapabilities.RetentionPolicy | RootCapabilities.PlaybackDescendants) &&
            descendantsSqlite.Capabilities == descendantsPostgres.Capabilities &&
            RootProfiles.MissingPrerequisites(descendantsPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(descendantsPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(descendantsPostgres) is { StoreSchema: 1, MessageProtocol: 14 } && DefinitionsCodec(descendantsPostgres) &&
            StoreDefinitionsRevision.Seed(descendantsSqlite) is { StoreSchema: 2, MessageProtocol: 17 } && DefinitionsCodec(descendantsSqlite),
            "private descendant Playback composes protocol 33, indexed scopes and independent provider definitions");
        using var schedulePostgres = KernelDb.ForPostgresRootScheduleInventoryQualification(options);
        using var scheduleSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootScheduleInventoryQualification);
        Check(schedulePostgres.RequiredFormat == new StoreFormat(3, 119, 1) && scheduleSqlite.RequiredFormat == schedulePostgres.RequiredFormat &&
            schedulePostgres.UsesRootScheduleInventory && scheduleSqlite.Capabilities == schedulePostgres.Capabilities &&
            RootProfiles.MissingPrerequisites(schedulePostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(schedulePostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(schedulePostgres) is { StoreSchema: 1, MessageProtocol: 15 } && DefinitionsCodec(schedulePostgres) &&
            StoreDefinitionsRevision.Seed(scheduleSqlite) is { StoreSchema: 2, MessageProtocol: 18 } && DefinitionsCodec(scheduleSqlite),
            "the schedule inventory uses a private protocol with its own definitions on both providers");
        using var settlementPostgres = KernelDb.ForPostgresRootScheduleSettlementQualification(options);
        using var settlementSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootScheduleSettlementQualification);
        Check(settlementPostgres.RequiredFormat == new StoreFormat(3, 120, 1) && settlementSqlite.RequiredFormat == settlementPostgres.RequiredFormat &&
            settlementPostgres.Capabilities == (schedulePostgres.Capabilities | RootCapabilities.ScheduleSettlement) &&
            settlementSqlite.Capabilities == settlementPostgres.Capabilities &&
            !schedulePostgres.UsesRootScheduleSettlement &&
            RootProfiles.MissingPrerequisites(settlementPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(settlementPostgres.RequiredFormat),
            "scheduled occurrence settlement has a private protocol and retains the installed inventory definitions");
        using var controlsPostgres = KernelDb.ForPostgresRootScheduleControlsQualification(options);
        using var controlsSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootScheduleControlsQualification);
        Check(controlsPostgres.RequiredFormat == new StoreFormat(3, 121, 1) && controlsSqlite.RequiredFormat == controlsPostgres.RequiredFormat &&
            controlsPostgres.Capabilities == (settlementPostgres.Capabilities | RootCapabilities.ScheduleControls) &&
            controlsSqlite.Capabilities == controlsPostgres.Capabilities &&
            !schedulePostgres.UsesRootScheduleControls && !settlementPostgres.UsesRootScheduleControls &&
            RootProfiles.MissingPrerequisites(controlsPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(controlsPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(controlsPostgres) is { StoreSchema: 1, MessageProtocol: 16 } && DefinitionsCodec(controlsPostgres) &&
            StoreDefinitionsRevision.Seed(controlsSqlite) is { StoreSchema: 2, MessageProtocol: 19 } && DefinitionsCodec(controlsSqlite),
            "trusted schedule controls are private with independently verified provider definitions");

        using var lineagePostgres = KernelDb.ForPostgresRootScheduleLineageQualification(options);
        using var lineageSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootScheduleLineageQualification);
        Check(lineagePostgres.RequiredFormat == new StoreFormat(3, 122, 1) && lineageSqlite.RequiredFormat == lineagePostgres.RequiredFormat &&
            lineagePostgres.Capabilities == (settlementPostgres.Capabilities | RootCapabilities.ScheduleLineage) &&
            lineageSqlite.Capabilities == lineagePostgres.Capabilities &&
            !settlementPostgres.UsesRootScheduleLineage &&
            !lineagePostgres.UsesRootScheduleControls && !controlsPostgres.UsesRootScheduleLineage &&
            RootProfiles.MissingPrerequisites(lineagePostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(lineagePostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(lineagePostgres) is { StoreSchema: 1, MessageProtocol: 17 } && DefinitionsCodec(lineagePostgres) &&
            StoreDefinitionsRevision.Seed(lineageSqlite) is { StoreSchema: 2, MessageProtocol: 20 } && DefinitionsCodec(lineageSqlite),
            "the occurrence lineage has a closed private profile and provider-specific definitions");
        using var preparedPostgres = KernelDb.ForPostgresRootPreparedStartsQualification(options);
        using var inlinePostgres = KernelDb.ForPostgresRootInlinePromotionQualification(options);
        using var inlineSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootInlinePromotionQualification);
        Check(inlinePostgres.RequiredFormat == new StoreFormat(3, 125, 1) &&
            inlineSqlite.RequiredFormat == inlinePostgres.RequiredFormat &&
            preparedPostgres.UsesRootPreparedStarts && !preparedPostgres.UsesRootInlinePromotion &&
            !inlinePostgres.UsesRootAuthoredEvents && !inlineSqlite.UsesRootAuthoredEvents &&
            !inlinePostgres.UsesRootEventStarts && !inlineSqlite.UsesRootEventStarts &&
            inlinePostgres.Capabilities == (preparedPostgres.Capabilities | RootCapabilities.InlinePromotion) &&
            inlineSqlite.Capabilities == inlinePostgres.Capabilities &&
            RootProfiles.MissingPrerequisites(inlinePostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(inlinePostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(inlinePostgres) is { StoreSchema: 1, MessageProtocol: 21 } && DefinitionsCodec(inlinePostgres) &&
            StoreDefinitionsRevision.Seed(inlineSqlite) is { StoreSchema: 2, MessageProtocol: 24 } && DefinitionsCodec(inlineSqlite),
            "inline promotion has its own private protocol and exact provider definitions");
        using var authoredPostgres = KernelDb.ForPostgresRootAuthoredEventsQualification(options);
        using var authoredSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootAuthoredEventsQualification);
        Check(authoredPostgres.RequiredFormat == new StoreFormat(3, 126, 1) && authoredSqlite.RequiredFormat == authoredPostgres.RequiredFormat &&
            authoredPostgres.Capabilities == (RootProfiles.PreparedStartsQualification | RootCapabilities.AuthoredEvents) &&
            authoredSqlite.Capabilities == authoredPostgres.Capabilities &&
            authoredPostgres.UsesRootAuthoredEvents && authoredSqlite.UsesRootAuthoredEvents &&
            !authoredPostgres.UsesRootInlinePromotion && !authoredSqlite.UsesRootInlinePromotion &&
            RootScheduleOwnerMode.Applies(authoredPostgres) && RootScheduleOwnerMode.Applies(authoredSqlite) &&
            RootProfiles.MissingPrerequisites(authoredPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(authoredPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(authoredPostgres) is { StoreSchema: 1, MessageProtocol: 20 } && DefinitionsCodec(authoredPostgres) &&
            StoreDefinitionsRevision.Seed(authoredSqlite) is { StoreSchema: 2, MessageProtocol: 23 } && DefinitionsCodec(authoredSqlite),
            "private authored events only widen the protocol-35 wire and write path on both physical providers");
        using var startEventsPostgres = KernelDb.ForPostgresRootEventStartsQualification(options);
        using var startEventsSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootEventStartsQualification);
        Check(startEventsPostgres.RequiredFormat == new StoreFormat(3, 127, 1) &&
            startEventsSqlite.RequiredFormat == startEventsPostgres.RequiredFormat &&
            startEventsPostgres.Capabilities == (authoredPostgres.Capabilities | RootCapabilities.EventStarts) &&
            startEventsSqlite.Capabilities == startEventsPostgres.Capabilities &&
            startEventsPostgres.UsesRootEventStarts && startEventsSqlite.UsesRootEventStarts &&
            !authoredPostgres.UsesRootEventStarts && !authoredSqlite.UsesRootEventStarts &&
            RootProfiles.MissingPrerequisites(startEventsPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(startEventsPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(startEventsPostgres) is { StoreSchema: 1, MessageProtocol: 23 } && DefinitionsCodec(startEventsPostgres) &&
            StoreDefinitionsRevision.Seed(startEventsSqlite) is { StoreSchema: 2, MessageProtocol: 26 } && DefinitionsCodec(startEventsSqlite),
            "private event starts add exact registration and settlement definitions without changing earlier formats");
        using var receiptsPostgres = KernelDb.ForPostgresRootEventStartReceiptsQualification(options);
        using var receiptsSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootEventStartReceiptsQualification);
        Check(receiptsPostgres.RequiredFormat == new StoreFormat(3, 128, 1) && receiptsSqlite.RequiredFormat == receiptsPostgres.RequiredFormat &&
            receiptsPostgres.Capabilities == (startEventsPostgres.Capabilities | RootCapabilities.EventStartReceipts) &&
            receiptsSqlite.Capabilities == receiptsPostgres.Capabilities &&
            !startEventsPostgres.UsesRootEventStartReceipts && !startEventsSqlite.UsesRootEventStartReceipts &&
            RootProfiles.MissingPrerequisites(receiptsPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(receiptsPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(receiptsPostgres) is { StoreSchema: 1, MessageProtocol: 24 } && DefinitionsCodec(receiptsPostgres) &&
            StoreDefinitionsRevision.Seed(receiptsSqlite) is { StoreSchema: 2, MessageProtocol: 27 } && DefinitionsCodec(receiptsSqlite),
            "bounded Event receipt retention has a distinct private profile and exact provider definitions");
        using var eventScanPostgres = KernelDb.ForPostgresRootEventStartScanQualification(options);
        using var eventScanSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootEventStartScanQualification);
        Check(eventScanPostgres.RequiredFormat == StoreFormat.RootEventStartScanQualification &&
            eventScanSqlite.RequiredFormat == eventScanPostgres.RequiredFormat &&
            eventScanPostgres.Capabilities == (receiptsPostgres.Capabilities | RootCapabilities.EventStartScan) &&
            eventScanSqlite.Capabilities == eventScanPostgres.Capabilities &&
            eventScanPostgres.UsesRootEventStartScan && eventScanSqlite.UsesRootEventStartScan &&
            !eventScanPostgres.UsesRootInlinePromotion && !eventScanSqlite.UsesRootInlinePromotion &&
            !receiptsPostgres.UsesRootEventStartScan && !receiptsSqlite.UsesRootEventStartScan &&
            RootProfiles.MissingPrerequisites(eventScanPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(eventScanPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(eventScanPostgres) is { StoreSchema: 1, MessageProtocol: 25 } && DefinitionsCodec(eventScanPostgres) &&
            StoreDefinitionsRevision.Seed(eventScanSqlite) is { StoreSchema: 2, MessageProtocol: 28 } && DefinitionsCodec(eventScanSqlite),
            "the earlier private profile isolates ordered Event replay from inline promotion");
        using var privateActivationPostgres = KernelDb.ForPostgresRootSharedActivationQualification(options);
        using var privateActivationSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootSharedActivationQualification);
        Check(privateActivationPostgres.RequiredFormat == StoreFormat.RootSharedActivationQualification &&
            privateActivationSqlite.RequiredFormat == privateActivationPostgres.RequiredFormat &&
            privateActivationPostgres.RequiredFormat != sharedPostgres.RequiredFormat &&
            privateActivationPostgres.Capabilities == RootProfiles.SharedActivationQualification &&
            privateActivationSqlite.Capabilities == privateActivationPostgres.Capabilities &&
            StoreDefinitionsRevision.Seed(privateActivationPostgres) is { StoreSchema: 1, MessageProtocol: 26 } && DefinitionsCodec(privateActivationPostgres) &&
            StoreDefinitionsRevision.Seed(privateActivationSqlite) is { StoreSchema: 2, MessageProtocol: 29 } && DefinitionsCodec(privateActivationSqlite),
            "the combined qualification profile retains its distinct store marker and exact DDL revisions");
        Check(EfStore.RenderPostgresFirstRootGuards(sharedPostgres) == EfStore.RenderPostgresFirstRootGuards(privateActivationPostgres),
            "the PostgreSQL shipped profile preserves the shared first-install root guards");
        using var publicEventsPostgres = KernelDb.ForPostgresRootPublicEventStartsQualification(options);
        using var publicEventsSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootPublicEventStartsQualification);
        Check(publicEventsPostgres.RequiredFormat == StoreFormat.RootPublicEventStartsQualification &&
            publicEventsSqlite.RequiredFormat == publicEventsPostgres.RequiredFormat &&
            publicEventsPostgres.Capabilities == (RootProfiles.SharedActivationQualification | RootCapabilities.PublicEventStarts) &&
            publicEventsSqlite.Capabilities == publicEventsPostgres.Capabilities &&
            !privateActivationPostgres.UsesRootPublicEventStarts && !privateActivationSqlite.UsesRootPublicEventStarts &&
            !publicEventsPostgres.UsesRootDirectTestRuns && !publicEventsSqlite.UsesRootDirectTestRuns &&
            RootProfiles.MissingPrerequisites(publicEventsPostgres.Capabilities) == RootCapabilities.None &&
            StoreDefinitionsRevision.Seed(publicEventsPostgres) is { StoreSchema: 1, MessageProtocol: 27 } && DefinitionsCodec(publicEventsPostgres) &&
            StoreDefinitionsRevision.Seed(publicEventsSqlite) is { StoreSchema: 2, MessageProtocol: 30 } && DefinitionsCodec(publicEventsSqlite),
            "private outside Events carry their own marker and definitions while preserving shared activation");
        using var publicHostPostgres = KernelDb.ForPostgresRootPublicEventHostQualification(options, new("fixture", ProtectsStarts: true));
        using var publicHostSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootPublicEventHostQualification, new("fixture", ProtectsStarts: false));
        Check(publicHostPostgres.RequiredFormat == StoreFormat.RootPublicEventHostQualification &&
            publicHostSqlite.RequiredFormat == publicHostPostgres.RequiredFormat &&
            publicHostPostgres.Capabilities == (publicEventsPostgres.Capabilities | RootCapabilities.PublicEventHost) &&
            publicHostSqlite.Capabilities == publicHostPostgres.Capabilities &&
            publicHostPostgres.PublicEventHost is { ProtectsStarts: true } && publicHostSqlite.PublicEventHost is { ProtectsStarts: false } &&
            !privateActivationPostgres.UsesRootPublicEventHost && !privateActivationSqlite.UsesRootPublicEventHost &&
            !publicEventsPostgres.UsesRootPublicEventHost && !publicEventsSqlite.UsesRootPublicEventHost &&
            RootProfiles.MissingPrerequisites(publicHostPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(publicHostPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(publicHostPostgres) is { StoreSchema: 1, MessageProtocol: 29 } && DefinitionsCodec(publicHostPostgres) &&
            StoreDefinitionsRevision.Seed(publicHostSqlite) is { StoreSchema: 2, MessageProtocol: 32 } && DefinitionsCodec(publicHostSqlite),
            "the public Event host binding has separate private wire and provider definitions in both host modes");
        using var keyedPostgres = KernelDb.ForPostgresRootKeyedStartsQualification(options);
        using var keyedSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootKeyedStartsQualification);
        Check(keyedPostgres.RequiredFormat == StoreFormat.RootKeyedStartsQualification &&
            keyedSqlite.RequiredFormat == keyedPostgres.RequiredFormat &&
            keyedPostgres.Capabilities == (RootProfiles.SharedActivationQualification | RootCapabilities.KeyedStarts) &&
            keyedSqlite.Capabilities == keyedPostgres.Capabilities && keyedPostgres.UsesRootKeyedStarts && keyedSqlite.UsesRootKeyedStarts &&
            !privateActivationPostgres.UsesRootKeyedStarts && !privateActivationSqlite.UsesRootKeyedStarts &&
            RootProfiles.MissingPrerequisites(keyedPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(keyedPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(keyedPostgres) is { StoreSchema: 1, MessageProtocol: 28 } && DefinitionsCodec(keyedPostgres) &&
            StoreDefinitionsRevision.Seed(keyedSqlite) is { StoreSchema: 2, MessageProtocol: 31 } && DefinitionsCodec(keyedSqlite),
            "caller-key lives have a distinct private profile and per-provider definitions");
        using var testPostgres = KernelDb.ForPostgresRootDirectTestRunQualification(options);
        using var testSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(), StoreFormat.RootDirectTestRunQualification);
        Check(testPostgres.RequiredFormat.MessageProtocol == 131 && testSqlite.RequiredFormat == testPostgres.RequiredFormat &&
            testPostgres.Capabilities == (RootProfiles.PreparedStartsQualification | RootCapabilities.DirectTestRuns) &&
            testSqlite.Capabilities == testPostgres.Capabilities &&
            testPostgres.UsesRootDirectTestRuns && testSqlite.UsesRootDirectTestRuns &&
            !testPostgres.UsesRootInlinePromotion && !testSqlite.UsesRootInlinePromotion &&
            !inlinePostgres.UsesRootDirectTestRuns && !inlineSqlite.UsesRootDirectTestRuns &&
            !privateActivationPostgres.UsesRootDirectTestRuns && !privateActivationSqlite.UsesRootDirectTestRuns &&
            !testPostgres.UsesRootAuthoredEvents && !testSqlite.UsesRootAuthoredEvents &&
            !testPostgres.UsesRootEventStarts && !testSqlite.UsesRootEventStarts &&
            RootScheduleOwnerMode.Applies(testPostgres) && RootScheduleOwnerMode.Applies(testSqlite) &&
            RootProfiles.MissingPrerequisites(testPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(testPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(testPostgres) is { StoreSchema: 1, MessageProtocol: 20 } && DefinitionsCodec(testPostgres) &&
            StoreDefinitionsRevision.Seed(testSqlite) is { StoreSchema: 2, MessageProtocol: 23 } && DefinitionsCodec(testSqlite),
            "private Test Runs share the installed definitions and require their own protocol on both providers");
        using var ephemeralTestPostgres = KernelDb.ForPostgresRootEphemeralTestRunQualification(options);
        using var ephemeralTestSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootEphemeralTestRunQualification);
        Check(ephemeralTestPostgres.RequiredFormat == StoreFormat.RootEphemeralTestRunQualification &&
            ephemeralTestSqlite.RequiredFormat == ephemeralTestPostgres.RequiredFormat &&
            ephemeralTestPostgres.RequiredFormat != testPostgres.RequiredFormat &&
            ephemeralTestPostgres.Capabilities == (privateActivationPostgres.Capabilities | RootCapabilities.DirectTestRuns) &&
            ephemeralTestSqlite.Capabilities == ephemeralTestPostgres.Capabilities &&
            ephemeralTestPostgres.UsesRootEphemeralTestRuns && ephemeralTestSqlite.UsesRootEphemeralTestRuns &&
            !ephemeralTestPostgres.UsesRootAttachedTestRuns && !ephemeralTestSqlite.UsesRootAttachedTestRuns &&
            !ephemeralTestPostgres.UsesRootHeldEphemeralRequestTestRuns && !ephemeralTestSqlite.UsesRootHeldEphemeralRequestTestRuns &&
            !ephemeralTestPostgres.UsesRootPublicEventStarts && !ephemeralTestSqlite.UsesRootPublicEventStarts &&
            !ephemeralTestPostgres.UsesRootKeyedStarts && !ephemeralTestSqlite.UsesRootKeyedStarts &&
            !keyedPostgres.UsesRootDirectTestRuns && !keyedSqlite.UsesRootDirectTestRuns &&
            RootProfiles.MissingPrerequisites(ephemeralTestPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(ephemeralTestPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(ephemeralTestPostgres) is { StoreSchema: 1, MessageProtocol: 26 } && DefinitionsCodec(ephemeralTestPostgres) &&
            StoreDefinitionsRevision.Seed(ephemeralTestSqlite) is { StoreSchema: 2, MessageProtocol: 29 } && DefinitionsCodec(ephemeralTestSqlite),
            "Ephemeral Test Runs qualify privately on the frozen shared activation definitions on both providers");
        mapped |= backlog.Capabilities | terminalOutput.Capabilities | children.Capabilities | sequencedPostgres.Capabilities |
            playbackPostgres.Capabilities | descendantsPostgres.Capabilities | controlsPostgres.Capabilities | lineagePostgres.Capabilities |
            inlinePostgres.Capabilities | authoredPostgres.Capabilities | startEventsPostgres.Capabilities |
            receiptsPostgres.Capabilities | eventScanPostgres.Capabilities | testPostgres.Capabilities | publicEventsPostgres.Capabilities |
            keyedPostgres.Capabilities | publicHostPostgres.Capabilities;
        using var pagedPostgres = KernelDb.ForPostgresRootPagedPublicEventsQualification(options);
        using var pagedSqlite = KernelDb.ForSqliteRootRuntime(sqliteOptions, new SqliteAdmissionDefinitions(),
            StoreFormat.RootPagedPublicEventsQualification);
        Check(pagedPostgres.RequiredFormat == StoreFormat.RootPagedPublicEventsQualification &&
            pagedSqlite.RequiredFormat == pagedPostgres.RequiredFormat &&
            pagedPostgres.Capabilities == (publicEventsPostgres.Capabilities | RootCapabilities.PagedPublicEvents) &&
            pagedSqlite.Capabilities == pagedPostgres.Capabilities &&
            !privateActivationPostgres.UsesRootPagedPublicEvents && !privateActivationSqlite.UsesRootPagedPublicEvents &&
            !publicEventsPostgres.UsesRootPagedPublicEvents && !publicEventsSqlite.UsesRootPagedPublicEvents &&
            RootProfiles.MissingPrerequisites(pagedPostgres.Capabilities) == RootCapabilities.None &&
            !RootProfiles.Formats.ContainsKey(pagedPostgres.RequiredFormat) &&
            StoreDefinitionsRevision.Seed(pagedPostgres) is { StoreSchema: 1, MessageProtocol: 30 } && DefinitionsCodec(pagedPostgres) &&
            StoreDefinitionsRevision.Seed(pagedSqlite) is { StoreSchema: 2, MessageProtocol: 33 } && DefinitionsCodec(pagedSqlite),
            "private paged Events carry an independent protocol and exact physical dispatch definitions");
        mapped |= pagedPostgres.Capabilities;
        using var previousShipped = KernelDb.ForPostgresRootShippedBeforeUserTasks(options);
        using var beforeCapture = KernelDb.ForPostgresRootShippedBeforeAssignmentCapture(options, new("fixture", ProtectsStarts: false));
        Check(previousShipped.RequiredFormat == StoreFormat.RootShippedBeforeUserTasks &&
            !RootProfiles.Formats.ContainsKey(previousShipped.RequiredFormat) &&
            beforeCapture.Capabilities == (previousShipped.Capabilities | RootCapabilities.UserTaskWaits),
            "protocol 39 adds user task waits to the earlier upgrade format");
        Check(beforeCapture.RequiredFormat == StoreFormat.RootShippedBeforeAssignmentCapture &&
            !RootProfiles.Formats.ContainsKey(beforeCapture.RequiredFormat) &&
            sharedPostgres.Capabilities == (beforeCapture.Capabilities | RootCapabilities.AssignmentCapture) &&
            RootProfiles.MissingPrerequisites(sharedPostgres.Capabilities) == RootCapabilities.None,
            "assignment capture extends the shared shipped protocol and retains protocol 39 only for upgrade");
        foreach (var capability in Enum.GetValues<RootCapabilities>().Where(c => c != RootCapabilities.None))
            Check(mapped.HasFlag(capability), $"capability {capability} is carried by at least one format");
        // S3 r2: every shipped set is closed under the prerequisite map, and each prerequisite is one that every shipped
        // carrier of its capability holds.
        foreach (var (name, _, format, _) in profiles)
            Check(RootProfiles.MissingPrerequisites(RootProfiles.Formats[format]) == RootCapabilities.None,
                $"{name} is closed under the prerequisite map");
        foreach (var (capability, needs) in RootProfiles.Prerequisites)
            Check(needs != RootCapabilities.None && (needs & capability) == 0 &&
                RootProfiles.Formats.Values.Where(set => set.HasFlag(capability)).All(set => set.HasFlag(needs)),
                $"{capability} needs {needs}, which every shipped set with {capability} carries");
        // The edge set itself is pinned, so dropping or widening one prerequisite fails here even when every shipped set stays closed.
        var expectedEdges = new Dictionary<RootCapabilities, RootCapabilities>
        {
            [RootCapabilities.Timers] = RootCapabilities.SelfProtocol,
            [RootCapabilities.Termination] = RootCapabilities.OperatorProtocol,
            [RootCapabilities.StableBody] = RootCapabilities.Termination,
            [RootCapabilities.TerminalSelection] = RootCapabilities.StableBody,
            [RootCapabilities.Retirement] = RootCapabilities.TerminalSelection,
            [RootCapabilities.TerminateThenDelete] = RootCapabilities.Retirement,
            [RootCapabilities.Retention] = RootCapabilities.TerminateThenDelete,
            [RootCapabilities.OperatorReplies] = RootCapabilities.TerminalSelection,
            [RootCapabilities.JobPreview] = RootCapabilities.JobProtocol,
            [RootCapabilities.TimedJobIssuance] = RootCapabilities.JobProtocol,
            [RootCapabilities.TimedJobSettlement] = RootCapabilities.JobProtocol,
            [RootCapabilities.TimedJobPreview] = RootCapabilities.TimedJobSettlement,
            [RootCapabilities.ParkInspection] = RootCapabilities.ParkOpening,
            [RootCapabilities.ParkArrivals] = RootCapabilities.ParkInspection,
            [RootCapabilities.ParkRecovery] = RootCapabilities.ParkArrivals | RootCapabilities.OperatorProtocol,
            [RootCapabilities.TimerRearm] = RootProfiles.ParkCompositionBase | RootCapabilities.Timers | RootCapabilities.ParkRecovery,
            [RootCapabilities.TerminalOutput] = RootCapabilities.TerminalSelection | RootCapabilities.Retention,
            [RootCapabilities.SequencedJournal] = RootCapabilities.Retention,
            [RootCapabilities.LiveEventWaits] = RootCapabilities.ReplyProtocol | RootCapabilities.ParkRecovery,
            [RootCapabilities.AuthoredEvents] = RootCapabilities.LiveEventWaits | RootCapabilities.SelfProtocol,
            [RootCapabilities.EventStarts] = RootCapabilities.AuthoredEvents | RootCapabilities.PreparedStarts,
            [RootCapabilities.EventStartReceipts] = RootCapabilities.EventStarts,
            [RootCapabilities.EventStartScan] = RootCapabilities.EventStartReceipts,
            [RootCapabilities.PublicEventStarts] = RootCapabilities.EventStartScan,
            [RootCapabilities.PublicEventHost] = RootCapabilities.PublicEventStarts,
            [RootCapabilities.PagedPublicEvents] = RootCapabilities.PublicEventStarts,
            [RootCapabilities.RetainedRootResponse] = RootCapabilities.PreparedStarts | RootCapabilities.StableBody,
            [RootCapabilities.AuthoredStandaloneEvents] = RootCapabilities.PagedPublicEvents | RootCapabilities.PublicEventHost,
            [RootCapabilities.PreparedWaitDelivery] = RootCapabilities.PreparedStarts | RootCapabilities.LiveEventWaits,
            [RootCapabilities.UserTaskWaits] = RootCapabilities.TimedJobPreview | RootCapabilities.StableBody |
                RootCapabilities.Timers | RootCapabilities.ParkRecovery,
            [RootCapabilities.DirectTestRuns] = RootCapabilities.PreparedStarts | RootCapabilities.LiveEventWaits,
            [RootCapabilities.HeldEphemeralRequestTestRuns] = RootCapabilities.DirectTestRuns | RootCapabilities.InlinePromotion |
                RootCapabilities.ReplyProtocol | RootCapabilities.Children,
            [RootCapabilities.KeyedStarts] = RootCapabilities.PreparedStarts | RootCapabilities.Retirement | RootCapabilities.Children,
            [RootCapabilities.Playback] = RootCapabilities.SequencedJournal,
            [RootCapabilities.PlaybackDescendants] = RootCapabilities.Playback,
            [RootCapabilities.RetentionPolicy] = RootCapabilities.Retention | RootCapabilities.TerminalSelection | RootCapabilities.ParkInspection,
            [RootCapabilities.ScheduleInventory] = RootCapabilities.Timers | RootCapabilities.ParkOpening,
            [RootCapabilities.ScheduleSettlement] = RootCapabilities.ScheduleInventory | RootCapabilities.JobProtocol,
            [RootCapabilities.ScheduleControls] = RootCapabilities.ScheduleInventory | RootCapabilities.TimedJobSettlement,
            [RootCapabilities.ScheduleLineage] = RootCapabilities.ScheduleSettlement | RootCapabilities.Children | RootCapabilities.Retirement,
            [RootCapabilities.AssignmentCapture] = RootCapabilities.SequencedJournal | RootCapabilities.Retention,
            [RootCapabilities.FailedDeliveryRecovery] = RootCapabilities.ParkRecovery | RootCapabilities.PublicEventStarts,
            [RootCapabilities.ProtectedPublicEventStarts] = RootCapabilities.EventStarts | RootCapabilities.PagedPublicEvents | RootCapabilities.PublicEventHost,
            [RootCapabilities.InlinePromotion] = RootCapabilities.PreparedStarts | RootCapabilities.SequencedJournal
        };
        Check(RootProfiles.Prerequisites.Count == expectedEdges.Count &&
            expectedEdges.All(edge => RootProfiles.Prerequisites.TryGetValue(edge.Key, out var needs) && needs == edge.Value),
            $"the prerequisite map is exactly the {expectedEdges.Count} pinned edges");
        // An unshipped composition must be closed: stable body without termination would write a shipped prefix over the wire layout.
        var unshipped = StoreFormat.Current with { MessageProtocol = 96 };
        var standaloneRearm = RootProfiles.Formats[StoreFormat.RootParkRecovery] | RootProfiles.Formats[StoreFormat.RootTimers] |
            RootCapabilities.TimerRearm;
        foreach (var (composition, missing) in new (RootCapabilities Set, RootCapabilities Missing)[]
                 {
                     (RootCapabilities.StableBody, RootCapabilities.Termination),
                     (RootCapabilities.StableBody | RootCapabilities.Termination, RootCapabilities.OperatorProtocol),
                     (RootCapabilities.ParkInspection, RootCapabilities.ParkOpening),
                     (standaloneRearm, RootProfiles.ParkCompositionBase & ~standaloneRearm),
                     (RootCapabilities.TimedJobPreview | RootCapabilities.JobProtocol, RootCapabilities.TimedJobSettlement),
                     (RootProfiles.Formats[StoreFormat.RootStableBody] | RootCapabilities.OperatorReplies, RootCapabilities.TerminalSelection)
                 })
        {
            try
            {
                KernelDb.ForUnshippedComposition(options, unshipped, composition).Dispose();
                Check(false, $"an unclosed composition {composition} was refused");
            }
            catch (ArgumentException error) when (error is not ArgumentOutOfRangeException)
            {
                Check(RootProfiles.MissingPrerequisites(composition) == missing && error.Message.Contains(missing.ToString(), StringComparison.Ordinal),
                    $"an unclosed composition {composition} is refused for lacking {missing}");
            }
        }
        using (var closed = KernelDb.ForUnshippedComposition(options, unshipped,
                   RootProfiles.Formats[StoreFormat.RootTerminalSelection] | RootProfiles.Formats[StoreFormat.RootTimedJobPreview] |
                   RootCapabilities.ReplyProtocol | RootCapabilities.OperatorReplies))
            Check(closed.RootStateFamily.Prefix == "!kernel-state/13:public-root-composed:timed-jobs+stable-body+replies:",
                "a closed composition with held operator replies and no retention is accepted");
        for (var i = 0; i < keys.Count; i++)
            for (var j = i + 1; j < keys.Count; j++)
                if (Equals(keys[i].Key, keys[j].Key)) Check(false, $"{keys[i].Name} and {keys[j].Name} share a model cache key");
        Check(keys.Select(k => k.Key).Distinct().Count() == keys.Count, $"{keys.Count} profiles get {keys.Count} distinct model cache keys");
        return failures == 0 ? 0 : 1;
    }

    internal enum TestRunProfile { Direct, Ephemeral, Attached, HeldEphemeralRequest }

    internal static async Task<int> RunDirectTestRunStoreAsync(bool postgres, TestRunProfile profile = TestRunProfile.Direct)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        const string node = "stock-test-run-profile-check";
        var actor = new PublicWorkflow([new NativeExecutionModel(new WorkflowRegistry())]);
        static void EndProcess(string reason) => throw new InvalidOperationException(reason);
        ProtectRootStartAsync refuse = (_, _) => ValueTask.FromResult(false);

        if (postgres)
        {
            var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                throw new InvalidOperationException("Use an empty dedicated PostgreSQL database.");
            var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
            KernelDb OpenStock() => PostgresPreviewHosting.CreateShippedContext(options, actor.Type, protectsStarts: true);
            await using (var empty = OpenStock())
                if (!await PostgresFixtureDatabase.IsEmptyAsync(empty, token))
                    throw new InvalidOperationException("The profile check requires an empty PostgreSQL database.");
            await (profile switch
            {
                TestRunProfile.HeldEphemeralRequest => PostgresPreviewHosting.InstallHeldEphemeralRequestQualificationAsync(options, token),
                TestRunProfile.Attached => PostgresPreviewHosting.InstallAttachedTestRunQualificationAsync(options, token),
                TestRunProfile.Ephemeral => PostgresPreviewHosting.InstallEphemeralTestRunQualificationAsync(options, token),
                _ => PostgresPreviewHosting.InstallDirectTestRunQualificationAsync(options, token)
            });
            var requests = PostgresPreviewHosting.CreateRequestsWithRootStartProtection(OpenStock, node, actor.Type, refuse);
            await MustRefuseAsync(() => PostgresPreviewHosting.StartAsync(OpenStock, node, actor, EndProcess,
                cancellationToken: token, requests: requests));
        }
        else
        {
            var directory = Directory.CreateTempSubdirectory("direct-test-run-profile");
            try
            {
                var path = Path.Combine(directory.FullName, "store.db");
                var privateStore = profile switch
                {
                    TestRunProfile.HeldEphemeralRequest => SqliteEmbeddedFoundation.ForHeldEphemeralRequestQualification(path, node, actor.Type, refuse),
                    TestRunProfile.Attached => SqliteEmbeddedFoundation.ForAttachedTestRunQualification(path, node, actor.Type, refuse),
                    TestRunProfile.Ephemeral => SqliteEmbeddedFoundation.ForEphemeralTestRunQualification(path, node, actor.Type, refuse),
                    _ => SqliteEmbeddedFoundation.ForDirectTestRunQualification(path, node, actor.Type, refuse)
                };
                await privateStore.InstallShippedAsync(token);
                var requests = SqliteEmbeddedHosting.CreateRequests(path, node, actor.Type, protectRootStart: refuse);
                await MustRefuseAsync(() => SqliteEmbeddedHosting.StartFoundationAsync(path, node, actor, EndProcess,
                    cancellationToken: token, requests: requests));
            }
            finally { directory.Delete(recursive: true); }
        }

        Console.WriteLine("The stock owner refused the installed private Test Run profile.");
        return 0;

        static async Task MustRefuseAsync(Func<Task<Kernel.Runtime.Hosting.RuntimeNode>> start)
        {
            try { await using var owner = await start(); }
            catch (StoreFormatException) { return; }
            throw new InvalidOperationException("The stock owner unexpectedly opened the private Test Run profile.");
        }
    }

    // Since #6350 the writer writes the projections: definitions stamp codec 2 with Playback, 1 with the sequenced journal only, else 0,
    // 2 more where the writer keeps the actor list, and 20 more for the Executable columns of the root birth and the root preparation.
    private static bool DefinitionsCodec(KernelDb db) =>
        StoreDefinitionsRevision.Seed(db)!.JournalCodec == (db.UsesRootPlayback ? 2 : db.UsesRootSequencedJournal ? 1 : 0) +
            (EfStore.WritesRootList(db) ? 2 : 0) + 30;
}
