using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Update;
using Npgsql;

namespace Kernel.EntityFramework;

public sealed class PartitionEntity
{
    public int Id { get; set; }
    public string? Owner { get; set; }
    public long Epoch { get; set; }
    public long? WindowStart { get; set; }
    public long? WindowEnd { get; set; }
    public long Position { get; set; }
    public bool Died { get; set; }          // the last take found another owner's lease expired
    internal int Backlog { get; set; }
}

public sealed class NodeEntity
{
    public string Id { get; set; } = "";
    public string ReadableStoreSchema { get; set; } = "";
    public string ReadableMessageProtocol { get; set; } = "";
    public string ReadableJournalCodec { get; set; } = "";
    public long SeenAt { get; set; }        // database time of the last heartbeat
    public long LeaseUntil { get; set; }    // K1b, the node lease: database time until which no other process may take this one's partitions
}

public sealed class InstanceEntity
{
    public string Id { get; set; } = "";
    public int Partition { get; set; }
    public string Model { get; set; } = "";
    public string Definition { get; set; } = "";
    public InstanceStatus Status { get; set; }
    public string State { get; set; } = "";
    public string? Jobs { get; set; }
    public long? NextJobGeneration { get; set; }
    public string? CustomHandles { get; set; }
    public long Revision { get; set; }
    public string? Parent { get; set; }
    public string? Fault { get; set; }
    public History History { get; set; }
    public bool Suspended { get; set; }
    public string? Children { get; set; }
    public int StateVersion { get; set; }
    public bool Retired { get; set; }
}

public sealed class ProjectionEntity
{
    public int Partition { get; set; }
    public long Position { get; set; }
}

public sealed class ViewEntity
{
    public string Instance { get; set; } = "";
    public int Partition { get; set; }
    public long Revision { get; set; }
    public int Commits { get; set; }
}

public sealed class MessageEntity
{
    public long JobGeneration { get; set; }
    public long InboxScope { get; set; }
    public byte[] IssuedWire { get; set; } = [];
    public byte[]? EventMatch { get; set; }
    // Only used while preparing this commit. EF maps public properties by convention.
    internal int SendOrdinal { get; set; }
    public string Id { get; set; } = "";
    public long Seq { get; set; }
    public int Partition { get; set; }
    public string Target { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Payload { get; set; }
    public string? Sender { get; set; }
    public string? Start { get; set; }
    public long Due { get; set; }           // 0 when the message is due at once
    public long Seen { get; set; }
    public int Attempts { get; set; }
    public long Trial { get; set; }         // the epoch at which it was last put on trial; 0 when never
    public long? KeepUntil { get; set; }
    public bool Done { get; set; }
    public string? ReplyTo { get; set; }    // a caller waiting on another node for what the turn that consumes it emits
}

public sealed class SubscriptionEntity
{
    public string Key { get; set; } = "";
    public string Instance { get; set; } = "";
    public string Wait { get; set; } = "";
    public int Partition { get; set; }
    public string? Start { get; set; }      // a subscription of kind start: the spec of the instance an event creates
}

public sealed class EventEntity
{
    public string Key { get; set; } = "";
    public string Id { get; set; } = "";
    public string? Payload { get; set; }
    public long KeepUntil { get; set; }
}

public sealed class JournalEntity
{
    public int Partition { get; set; }
    public long Position { get; set; }
    public string Instance { get; set; } = "";
    public long Revision { get; set; }
    public string Entries { get; set; } = "";
}

public class KernelDb : DbContext
{
    // One context type for every profile: a store format and the root capabilities it carries (RootProfiles). EF keys
    // its model cache by both (KernelModelCacheKeyFactory). Fresh opt-in databases seed their marker in the
    // same creation transaction as the schema. An existing database keeps its original marker.
    public KernelDb(DbContextOptions<KernelDb> options) : this(options, StoreFormat.Current, RootCapabilities.None) { }

    private KernelDb(DbContextOptions<KernelDb> options, StoreFormat format, RootCapabilities capabilities,
        bool sqliteShippedInstall = false, SqliteAdmissionDefinitions? sqliteRuntimeDefinitions = null,
        RootPublicEventHost? publicEventHost = null) : base(options)
    {
        RequiredFormat = format;
        Capabilities = capabilities;
        SqliteShippedInstall = sqliteShippedInstall;
        SqliteRuntimeDefinitions = sqliteRuntimeDefinitions;
        RootStateFamily = RootStateFamily.Of(capabilities);
        PublicEventHost = publicEventHost;
    }

    private static KernelDb Profile(DbContextOptions<KernelDb> options, StoreFormat format) =>
        new(options, format, RootProfiles.CapabilitiesOf(format));

    // A capability set under a format number no profile ships, for database-backed composition guards only: a qualification
    // set, or the shipped capability set under a guard's own number. Its format must be unshipped, so that its marker is
    // refused by every shipped profile, and the set must hold every prerequisite of its members.
    internal static KernelDb ForUnshippedComposition(DbContextOptions<KernelDb> options, StoreFormat format, RootCapabilities capabilities) =>
        RootProfiles.Formats.ContainsKey(format)
            ? throw new ArgumentOutOfRangeException(nameof(format), format, "A shipped format carries its own capabilities.")
            : RootProfiles.MissingPrerequisites(capabilities) is not RootCapabilities.None and var missing
                ? throw new ArgumentException($"The capability set lacks the prerequisites {missing}.", nameof(capabilities))
                : new(options, format, capabilities);

    internal bool SqliteShippedInstall { get; }
    internal bool UsesSqliteShippedInstall => SqliteShippedInstall && Database.IsSqlite();
    internal SqliteAdmissionDefinitions? SqliteRuntimeDefinitions { get; }
    internal bool UsesSqliteRootRuntime => SqliteRuntimeDefinitions is not null && UsesSqliteShippedInstall;
    internal StoreFormat RequiredFormat { get; }
    internal RootCapabilities Capabilities { get; }
    // The one state family this set writes and reads, with its terminal statuses.
    internal RootStateFamily RootStateFamily { get; }
    private bool Has(RootCapabilities capability) => (Capabilities & capability) != 0;
    internal bool UsesRootSelfProtocol => Has(RootCapabilities.SelfProtocol);
    internal bool UsesRootTimers => Has(RootCapabilities.Timers);
    internal bool UsesRootJobProtocol => Has(RootCapabilities.JobProtocol);
    internal bool UsesRootJobPreview => Has(RootCapabilities.JobPreview);
    internal bool UsesRootTimedJobIssuance => Has(RootCapabilities.TimedJobIssuance);
    internal bool UsesRootTimedJobPreview => Has(RootCapabilities.TimedJobPreview);
    internal bool UsesRootTimedJobSettlement => Has(RootCapabilities.TimedJobSettlement);
    internal bool SupportsCorePreview => RequiredFormat == StoreFormat.Current || UsesRootJobPreview || UsesRootTimedJobPreview;
    internal static KernelDb ForPostgresRootTimedJobPreview(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootTimedJobPreview);
    internal bool UsesRootParkOpening => Has(RootCapabilities.ParkOpening);
    internal bool UsesRootParkInspection => Has(RootCapabilities.ParkInspection);
    internal bool UsesRootParkArrivals => Has(RootCapabilities.ParkArrivals);
    internal bool UsesRootParkRecovery => Has(RootCapabilities.ParkRecovery);
    internal bool UsesRootChildren => Has(RootCapabilities.Children);
    internal bool UsesRootDueBacklog => Has(RootCapabilities.DueBacklog);
    internal bool UsesRootPrivateParkInputs => UsesRootSelfProtocol && UsesRootParkArrivals && UsesRootComposedParkRecovery;
    internal bool UsesRootTimerRearm => UsesRootPrivateParkInputs && Has(RootCapabilities.TimerRearm);
    internal bool UsesRootTerminalOutput => Has(RootCapabilities.TerminalOutput);
    internal bool UsesRootAssignmentCapture => Has(RootCapabilities.AssignmentCapture);
    internal bool UsesRetainedRootResponse => Has(RootCapabilities.RetainedRootResponse);
    internal bool UsesPreparedWaitDelivery => Has(RootCapabilities.PreparedWaitDelivery);
    internal bool UsesRootSequencedJournal => Has(RootCapabilities.SequencedJournal);
    internal bool UsesRootLiveEventWaits => Has(RootCapabilities.LiveEventWaits);
    internal bool UsesRootAuthoredEvents => Has(RootCapabilities.AuthoredEvents);
    internal bool UsesRootEventStarts => Has(RootCapabilities.EventStarts);
    internal bool UsesRootEventStartReceipts => Has(RootCapabilities.EventStartReceipts);
    internal bool UsesRootEventStartScan => Has(RootCapabilities.EventStartScan);
    internal bool UsesRootPublicEventStarts => Has(RootCapabilities.PublicEventStarts);
    internal bool UsesRootPublicEventHost => Has(RootCapabilities.PublicEventHost);
    internal RootPublicEventHost? PublicEventHost { get; }
    internal bool UsesRootPagedPublicEvents => Has(RootCapabilities.PagedPublicEvents);
    internal bool UsesAuthoredStandaloneEvents => Has(RootCapabilities.AuthoredStandaloneEvents);
    // The original standalone Event qualification retains its mandatory publisher and physical schema.
    internal bool AllowsDisabledAuthoredStandaloneEvents => UsesAuthoredStandaloneEvents &&
        RequiredFormat != StoreFormat.RootAuthoredStandaloneEventQualification;
    internal bool UsesRootKeyedStarts => Has(RootCapabilities.KeyedStarts);
    internal bool UsesRootRetentionPolicy => Has(RootCapabilities.RetentionPolicy);
    internal bool UsesRootPlayback => Has(RootCapabilities.Playback);
    internal bool UsesRootPlaybackDescendants => Has(RootCapabilities.PlaybackDescendants);
    internal bool UsesRootScheduleInventory => Has(RootCapabilities.ScheduleInventory);
    internal bool UsesRootScheduleSettlement => Has(RootCapabilities.ScheduleSettlement);
    internal bool UsesRootScheduleControls => Has(RootCapabilities.ScheduleControls);
    internal bool UsesRootScheduleLineage => Has(RootCapabilities.ScheduleLineage);
    internal bool UsesRootPreparedStarts => Has(RootCapabilities.PreparedStarts);
    internal bool UsesRootDirectTestRuns => Has(RootCapabilities.DirectTestRuns);
    internal bool UsesRootEphemeralTestRuns => RequiredFormat.SupportsIsolatedInlineQualification || UsesRootHeldEphemeralHttpTestRuns;
    internal bool UsesRootAttachedTestRuns => RequiredFormat.SupportsAttachedTestRunQualification || UsesRootHeldEphemeralHttpTestRuns;
    internal bool UsesRootHeldEphemeralHttpTestRuns => RequiredFormat == StoreFormat.RootHeldEphemeralHttpQualification ||
        Has(RootCapabilities.HeldEphemeralHttpTestRuns);
    internal bool UsesRootInlinePromotion => Has(RootCapabilities.InlinePromotion);
    internal uint? RootCommitMarker { get; set; }
    // The format generation that this context's latest pinned PostgreSQL operation read with the marker.
    internal int? SampledFormatGeneration { get; set; }
    // The marker table whose exclusive PostgreSQL format lock this context took last, by OID.
    internal long? ExclusiveFormatMarker { get; set; }
    internal ((uint Marker, uint Namespace, long Table) Physical, byte[] Key)? SharedInlineCommitSource { get; set; }
    internal bool SeparateRootFormatLock =>
        RequiredFormat == StoreFormat.RootShipped || UsesRootDueBacklog || UsesRootTerminalOutput || UsesRootChildren;
    internal bool UsesRootComposedParkRecovery =>
        UsesRootParkRecovery && (Capabilities & RootProfiles.ParkCompositionBase) == RootProfiles.ParkCompositionBase;
    // A composed set with Park and Termination (S5a, #4229): an operator command reaches a parked root, passes its withheld
    // inputs and is refused there with a journalled reason. The shipped root format carries both;
    // the qualification profiles 5, 11-17 and 19-22 carry one at most and keep their paths.
    internal bool UsesRootParkedOperators => UsesRootParkOpening && UsesRootTermination;
    // S5b: a Park records its opening revision with Park arrivals and in every parked-operator set, so its Park selection
    // names the revision and time. The actor list projects that revision where Park selections are sealed.
    internal bool RecordsRootParkRevision => UsesRootParkArrivals || UsesRootParkedOperators;
    internal bool ProjectsRootParkRevision => UsesRootParkInspection && (UsesRootParkRecovery || UsesRootParkedOperators);
    internal static KernelDb ForPostgresRootParkRecovery(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootParkRecovery);
    internal static KernelDb ForPostgresRootChildrenQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.PostgresRootChildrenQualification, RootProfiles.ChildQualification);
    internal static KernelDb ForPostgresAuthoredStandaloneEventQualification(DbContextOptions<KernelDb> options, RootPublicEventHost host) =>
        new(options, StoreFormat.RootAuthoredStandaloneEventQualification, RootProfiles.AuthoredStandaloneEventQualification,
            publicEventHost: host);

    internal static KernelDb ForPostgresOptionalAuthoredStandaloneEventsQualification(DbContextOptions<KernelDb> options, RootPublicEventHost host) =>
        new(options, StoreFormat.RootOptionalAuthoredStandaloneEventsQualification, RootProfiles.OptionalAuthoredStandaloneEventsQualification,
            publicEventHost: host);

    internal static KernelDb ForPostgresRootShipped(DbContextOptions<KernelDb> options, RootPublicEventHost? publicEventHost = null) =>
        new(options, StoreFormat.RootShipped, RootProfiles.Shipped, publicEventHost: publicEventHost);
    internal static KernelDb ForPostgresRootShippedBeforeAssignmentCapture(DbContextOptions<KernelDb> options, RootPublicEventHost host) =>
        new(options, StoreFormat.RootShippedBeforeAssignmentCapture, RootProfiles.ShippedBeforeAssignmentCapture, publicEventHost: host);
    internal static KernelDb ForPostgresRootShippedBeforeUserTasks(DbContextOptions<KernelDb> options, RootPublicEventHost? publicEventHost = null) =>
        new(options, StoreFormat.RootShippedBeforeUserTasks, RootProfiles.ShippedBeforeUserTasks, publicEventHost: publicEventHost);
    internal static KernelDb ForPostgresRootSequencedJournalQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootSequencedJournalQualification, RootProfiles.SequencedJournalQualification);
    internal static KernelDb ForPostgresRootPlaybackQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootPlaybackQualification, RootProfiles.PlaybackQualification);
    internal static KernelDb ForPostgresRootPlaybackDescendantsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootPlaybackDescendantsQualification, RootProfiles.PlaybackDescendantsQualification);
    internal static KernelDb ForPostgresRootEventStartsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootEventStartsQualification, RootProfiles.EventStartsQualification);
    internal static KernelDb ForPostgresRootEventStartReceiptsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootEventStartReceiptsQualification, RootProfiles.EventStartReceiptsQualification);
    internal static KernelDb ForPostgresRootEventStartScanQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootEventStartScanQualification, RootProfiles.EventStartScanQualification);
    internal static KernelDb ForPostgresRootSharedActivationQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootSharedActivationQualification, RootProfiles.SharedActivationQualification);
    internal static KernelDb ForPostgresRootPublicEventStartsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootPublicEventStartsQualification, RootProfiles.PublicEventStartsQualification);
    internal static KernelDb ForPostgresRootPublicEventHostQualification(DbContextOptions<KernelDb> options, RootPublicEventHost host) =>
        new(options, StoreFormat.RootPublicEventHostQualification, RootProfiles.PublicEventHostQualification, publicEventHost: host);
    internal static KernelDb ForPostgresRootPagedPublicEventsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootPagedPublicEventsQualification, RootProfiles.PagedPublicEventsQualification);
    internal static KernelDb ForPostgresRootKeyedStartsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootKeyedStartsQualification, RootProfiles.KeyedStartsQualification);
    internal static KernelDb ForPostgresRootAuthoredEventsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootAuthoredEventsQualification, RootProfiles.AuthoredEventsQualification);
    internal static KernelDb ForPostgresRootLiveEventQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootLiveEventQualification, RootProfiles.LiveEventQualification);
    internal static KernelDb ForPostgresRootScheduleInventoryQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootScheduleInventoryQualification, RootProfiles.ScheduleInventoryQualification);
    internal static KernelDb ForPostgresRootScheduleSettlementQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootScheduleSettlementQualification, RootProfiles.ScheduleSettlementQualification);

    internal static KernelDb ForPostgresRootScheduleControlsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootScheduleControlsQualification, RootProfiles.ScheduleControlsQualification);
    internal static KernelDb ForPostgresRootScheduleLineageQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootScheduleLineageQualification, RootProfiles.ScheduleLineageQualification);
    internal static KernelDb ForPostgresRootPreparedStartsQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootPreparedStartsQualification, RootProfiles.PreparedStartsQualification);
    internal static KernelDb ForPostgresRootDirectTestRunQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootDirectTestRunQualification, RootProfiles.DirectTestRunQualification);
    internal static KernelDb ForPostgresRootEphemeralTestRunQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootEphemeralTestRunQualification, RootProfiles.EphemeralTestRunQualification);
    internal static KernelDb ForPostgresRootAttachedTestRunQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootAttachedTestRunQualification, RootProfiles.EphemeralTestRunQualification);
    internal static KernelDb ForPostgresRootHeldEphemeralHttpQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootHeldEphemeralHttpQualification, RootProfiles.EphemeralTestRunQualification);
    internal static KernelDb ForPostgresRetainedRootResponseQualification(DbContextOptions<KernelDb> options, RootPublicEventHost host) =>
        new(options, StoreFormat.RootRetainedResponseQualification, RootProfiles.RetainedResponseQualification, publicEventHost: host);
    internal static KernelDb ForPostgresPreparedWaitQualification(DbContextOptions<KernelDb> options, RootPublicEventHost host) =>
        new(options, StoreFormat.RootPreparedWaitQualification, RootProfiles.PreparedWaitQualification, publicEventHost: host);
    internal static KernelDb ForPostgresRootInlinePromotionQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootInlinePromotionQualification, RootProfiles.InlinePromotionQualification);
    internal static KernelDb ForPostgresRootManagedSchedulesQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootManagedSchedulesQualification, RootProfiles.ManagedSchedulesQualification);
    internal static KernelDb ForPostgresRootSelfTimedQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootSelfTimedQualification, RootProfiles.SelfTimedQualification);
    internal static KernelDb ForSqliteRootSelfTimedQualification(DbContextOptions<KernelDb> options, SqliteAdmissionDefinitions definitions) =>
        new(options, StoreFormat.RootSelfTimedQualification, RootProfiles.SelfTimedQualification, sqliteShippedInstall: true,
            sqliteRuntimeDefinitions: definitions);
    internal static KernelDb ForPostgresRootSelfTimedParkQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootSelfTimedParkQualification, RootProfiles.SelfTimedParkQualification);
    internal static KernelDb ForSqliteRootSelfTimedParkQualification(DbContextOptions<KernelDb> options, SqliteAdmissionDefinitions definitions) =>
        new(options, StoreFormat.RootSelfTimedParkQualification, RootProfiles.SelfTimedParkQualification, sqliteShippedInstall: true,
            sqliteRuntimeDefinitions: definitions);
    internal static KernelDb ForPostgresRootTimerRearmQualification(DbContextOptions<KernelDb> options) =>
        ForUnshippedComposition(options, StoreFormat.RootTimerRearmQualification, RootProfiles.TimerRearmQualification);
    internal static KernelDb ForSqliteRootTimerRearmQualification(DbContextOptions<KernelDb> options, SqliteAdmissionDefinitions definitions) =>
        new(options, StoreFormat.RootTimerRearmQualification, RootProfiles.TimerRearmQualification, sqliteShippedInstall: true,
            sqliteRuntimeDefinitions: definitions);
    internal static KernelDb ForSqliteRootShipped(DbContextOptions<KernelDb> options, StoreFormat? qualificationFormat = null,
        RootPublicEventHost? publicEventHost = null) => ForSqliteRootFormat(options, qualificationFormat, definitions: null, publicEventHost);
    internal static KernelDb ForSqliteRootRuntime(DbContextOptions<KernelDb> options, SqliteAdmissionDefinitions definitions,
        StoreFormat? qualificationFormat = null, RootPublicEventHost? publicEventHost = null) =>
        ForSqliteRootFormat(options, qualificationFormat, definitions, publicEventHost);
    private static KernelDb ForSqliteRootFormat(DbContextOptions<KernelDb> options, StoreFormat? qualificationFormat,
        SqliteAdmissionDefinitions? definitions, RootPublicEventHost? publicEventHost)
    {
        if (qualificationFormat == StoreFormat.SqliteRootChildrenQualification)
            return new(options, qualificationFormat.Value, RootProfiles.ChildQualification, sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootSequencedJournalQualification)
            return new(options, qualificationFormat.Value, RootProfiles.SequencedJournalQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootPlaybackQualification)
            return new(options, qualificationFormat.Value, RootProfiles.PlaybackQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootPlaybackDescendantsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.PlaybackDescendantsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootEventStartsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.EventStartsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootEventStartReceiptsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.EventStartReceiptsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootEventStartScanQualification)
            return new(options, qualificationFormat.Value, RootProfiles.EventStartScanQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootSharedActivationQualification)
            return new(options, qualificationFormat.Value, RootProfiles.SharedActivationQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootAuthoredStandaloneEventQualification)
            return new(options, qualificationFormat.Value, RootProfiles.AuthoredStandaloneEventQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
        if (qualificationFormat == StoreFormat.RootOptionalAuthoredStandaloneEventsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.OptionalAuthoredStandaloneEventsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
        if (qualificationFormat == StoreFormat.RootPagedPublicEventsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.PagedPublicEventsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootPreparedWaitQualification)
            return new(options, qualificationFormat.Value, RootProfiles.PreparedWaitQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
        if (qualificationFormat == StoreFormat.RootShippedBeforeAssignmentCapture)
            return new(options, qualificationFormat.Value, RootProfiles.ShippedBeforeAssignmentCapture,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
        if (qualificationFormat == StoreFormat.RootShippedBeforeUserTasks)
            return new(options, qualificationFormat.Value, RootProfiles.ShippedBeforeUserTasks,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
        if (qualificationFormat == StoreFormat.RootRetainedResponseQualification)
            return new(options, qualificationFormat.Value, RootProfiles.RetainedResponseQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
        if (qualificationFormat == StoreFormat.RootPublicEventStartsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.PublicEventStartsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootPublicEventHostQualification)
            return new(options, qualificationFormat.Value, RootProfiles.PublicEventHostQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
        if (qualificationFormat == StoreFormat.RootKeyedStartsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.KeyedStartsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootAuthoredEventsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.AuthoredEventsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootLiveEventQualification)
            return new(options, qualificationFormat.Value, RootProfiles.LiveEventQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootScheduleInventoryQualification)
            return new(options, qualificationFormat.Value, RootProfiles.ScheduleInventoryQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootScheduleSettlementQualification)
            return new(options, qualificationFormat.Value, RootProfiles.ScheduleSettlementQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootScheduleControlsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.ScheduleControlsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootScheduleLineageQualification)
            return new(options, qualificationFormat.Value, RootProfiles.ScheduleLineageQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootPreparedStartsQualification)
            return new(options, qualificationFormat.Value, RootProfiles.PreparedStartsQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootDirectTestRunQualification)
            return new(options, qualificationFormat.Value, RootProfiles.DirectTestRunQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat is { SupportsIsolatedInlineQualification: true })
            return new(options, qualificationFormat.Value, RootProfiles.EphemeralTestRunQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootInlinePromotionQualification)
            return new(options, qualificationFormat.Value, RootProfiles.InlinePromotionQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        if (qualificationFormat == StoreFormat.RootManagedSchedulesQualification)
            return new(options, qualificationFormat.Value, RootProfiles.ManagedSchedulesQualification,
                sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
        return qualificationFormat is { } format
            ? ForRootTerminalOutputQualification(options, sqliteShippedInstall: true, definitions, format)
            : new(options, StoreFormat.RootShipped, RootProfiles.Shipped, sqliteShippedInstall: true,
                sqliteRuntimeDefinitions: definitions, publicEventHost: publicEventHost);
    }

    internal static KernelDb ForRootTerminalOutputQualification(DbContextOptions<KernelDb> options,
        bool sqliteShippedInstall = false, SqliteAdmissionDefinitions? definitions = null, StoreFormat? format = null)
    {
        var required = format ?? StoreFormat.RootTerminalOutputQualification;
        var capabilities = required == StoreFormat.RootTerminalOutputQualification ? RootProfiles.TerminalOutputQualification
            : required == StoreFormat.RootS6TerminalOutputQualification ? RootProfiles.S6TerminalOutputQualification
            : throw new ArgumentOutOfRangeException(nameof(format), format, "Use a terminal output qualification profile.");
        return new(options, required, capabilities, sqliteShippedInstall: sqliteShippedInstall, sqliteRuntimeDefinitions: definitions);
    }

    internal static KernelDb ForRootDueBacklogQualification(DbContextOptions<KernelDb> options, SqliteAdmissionDefinitions? definitions = null) =>
        new(options, StoreFormat.RootDueBacklogQualification, RootProfiles.ParkRecoveryComposition | RootCapabilities.DueBacklog,
            sqliteShippedInstall: definitions is not null, sqliteRuntimeDefinitions: definitions);
    internal static KernelDb ForSqliteParkArrivalsQualification(DbContextOptions<KernelDb> options, SqliteAdmissionDefinitions? definitions = null) =>
        new(options, StoreFormat.SqliteParkArrivalsQualification, RootProfiles.ParkCompositionBase | RootCapabilities.ParkArrivals,
            sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
    internal static KernelDb ForSqliteParkRecoveryQualification(DbContextOptions<KernelDb> options, SqliteAdmissionDefinitions? definitions = null) =>
        new(options, StoreFormat.SqliteParkRecoveryQualification, RootProfiles.ParkCompositionBase | RootProfiles.Formats[StoreFormat.RootParkRecovery],
            sqliteShippedInstall: true, sqliteRuntimeDefinitions: definitions);
    internal static KernelDb ForPostgresRootParkArrivals(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootParkArrivals);
    internal static KernelDb ForPostgresRootParkInspection(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootParkInspection);
    internal bool RequiresPinnedRootNamespace => UsesRootRetirement || UsesRootParkOpening;
    // A qualified list carries workflow history only in a pinned namespace. Retirement deletes a retired root's history
    // row in its own commit and the history reader binds to the qualified list (S4), so any other closed set with a
    // qualified list in a pinned namespace carries history, a later shipped one included. The shipped formats 13 to 17
    // keep refusing it as they shipped, named by format.
    private static readonly HashSet<StoreFormat> HistoryRefusingFormats = [StoreFormat.RootTerminalSelection, StoreFormat.RootRetirement,
        StoreFormat.RootTerminateThenDelete, StoreFormat.RootRetention, StoreFormat.RootOperatorReplies];
    internal bool SupportsRootWorkflowHistory => !(UsesRootTerminalSelection || UsesRootRetirement) ||
        RequiresPinnedRootNamespace && !HistoryRefusingFormats.Contains(RequiredFormat);
    internal static KernelDb ForPostgresRootParkOpening(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootParkOpening);
    internal bool UsesRootReplyProtocol => Has(RootCapabilities.ReplyProtocol);
    internal static KernelDb ForPostgresRootReplies(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootReplies);
    internal bool UsesRootValueProtocol => Has(RootCapabilities.ValueProtocol);
    internal static KernelDb ForPostgresRootValues(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootValues);
    internal static KernelDb ForPostgresRootJobs(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootJobs);
    internal static KernelDb ForPostgresRootTimedJobIssuance(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootTimedJobIssuance);
    internal static KernelDb ForPostgresRootTimedJobSettlement(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootTimedJobSettlement);
    internal bool UsesRootOperatorProtocol => Has(RootCapabilities.OperatorProtocol);
    internal bool UsesRootTermination => Has(RootCapabilities.Termination);
    internal bool UsesRootStableBody => Has(RootCapabilities.StableBody);
    internal bool UsesRootTerminalSelection => Has(RootCapabilities.TerminalSelection);
    internal bool UsesRootRetirement => Has(RootCapabilities.Retirement);
    internal bool UsesRootTerminateThenDelete => Has(RootCapabilities.TerminateThenDelete);
    internal bool UsesRootRetention => Has(RootCapabilities.Retention);
    internal bool UsesRootOperatorReplies => Has(RootCapabilities.OperatorReplies);
    internal static KernelDb ForPostgresRootOperatorReplies(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootOperatorReplies);
    internal static KernelDb ForPostgresRootRetention(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootRetention);
    internal static KernelDb ForPostgresRootTerminateThenDelete(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootTerminateThenDelete);
    internal static KernelDb ForPostgresRootRetirement(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootRetirement);
    internal static KernelDb ForPostgresRootTerminalSelection(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootTerminalSelection);
    internal static KernelDb ForPostgresRootStableBody(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootStableBody);
    internal static KernelDb ForPostgresRootTerminations(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootTerminations);
    internal static KernelDb ForPostgresRootOperators(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootOperators);
    internal static KernelDb ForPostgresRootTimers(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootTimers);
    internal static KernelDb ForPostgresRootSelf(DbContextOptions<KernelDb> options) => Profile(options, StoreFormat.RootSelf);

    internal List<RetiredReply>? RetiredReplies { get; set; }
    internal Dictionary<string,string> AliasGuards {get;}=new(StringComparer.Ordinal);
    internal HashSet<string> InsertAliasGuards {get;}=new(StringComparer.Ordinal);
    internal HashSet<string> GuardedAliases {get;}=new(StringComparer.Ordinal);
    internal DbSet<StoreVersionEntity> StoreVersions => Set<StoreVersionEntity>();
    public DbSet<PartitionEntity> Partitions => Set<PartitionEntity>();
    public DbSet<NodeEntity> Nodes => Set<NodeEntity>();
    public DbSet<InstanceEntity> Instances => Set<InstanceEntity>();
    public DbSet<MessageEntity> Messages => Set<MessageEntity>();
    public DbSet<SubscriptionEntity> Subscriptions => Set<SubscriptionEntity>();
    public DbSet<EventEntity> Events => Set<EventEntity>();
    public DbSet<JournalEntity> Journal => Set<JournalEntity>();
    public DbSet<ProjectionEntity> Projections => Set<ProjectionEntity>();
    public DbSet<ViewEntity> Views => Set<ViewEntity>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ReplaceService<IComparer<IReadOnlyModificationCommand>, SendOrderComparer>();
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, KernelModelCacheKeyFactory>();
        // D5 (K1), ENGINES.md E7: SQL Server's and MySQL's providers put at most 42 statements in one command unless told,
        // so a flush of 100 instances was several round trips. The store tells them 1,000, as the cost runs do; a context
        // that sets its own MaxBatchSize keeps it.
        if (optionsBuilder.Options.Extensions.OfType<RelationalOptionsExtension>().FirstOrDefault() is { MaxBatchSize: null } relational &&
            relational.GetType().Name is "SqlServerOptionsExtension" or "MySQLOptionsExtension")
            ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(relational.WithMaxBatchSize(1000));
        MySqlCommandBatchPreparer.Configure(optionsBuilder);
        optionsBuilder.AddInterceptors(AliasUpdateGuard.Instance, PostgresProvedSources.Invalidator.Instance);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        var sqliteShippedInstall = UsesSqliteShippedInstall;
        if (UsesRootSelfProtocol && !Database.IsNpgsql() && !sqliteShippedInstall)
            throw new NotSupportedException("The continuation profile requires PostgreSQL or a qualified SQLite root store.");
        if (UsesRootJobProtocol && !Database.IsNpgsql() && !sqliteShippedInstall)
            throw new NotSupportedException("The generated-root job profile requires PostgreSQL.");
        if (UsesRootReplyProtocol && !Database.IsNpgsql() && !sqliteShippedInstall)
            throw new NotSupportedException("The generated-root held reply profile requires PostgreSQL.");
        if (UsesRootValueProtocol && !Database.IsNpgsql())
            throw new NotSupportedException("The generated-root value qualification requires PostgreSQL.");
        if (UsesRootParkOpening && !Database.IsNpgsql() && !sqliteShippedInstall)
            throw new NotSupportedException("The Park opening qualification requires PostgreSQL.");
        if (UsesRootOperatorProtocol && !Database.IsNpgsql() && !sqliteShippedInstall)
            throw new NotSupportedException("The operator command profile requires PostgreSQL.");
        model.Entity<StoreVersionEntity>(entity =>
        {
            entity.ToTable(StoreVersionEntity.Table);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.HasData(new StoreVersionEntity
            {
                Id = StoreVersionEntity.MarkerId,
                StoreSchema = StoreVersionEntity.StoreSchemaVersion,
                MessageProtocol = RequiredFormat.MessageProtocol,
                JournalCodec = StoreVersionEntity.JournalCodecVersion
            });
            if (StoreDefinitionsRevision.Seed(this) is { } definitions) entity.HasData(definitions);
        });
        if (RootScheduleOwnerMode.Applies(this)) RootScheduleOwnerMode.ConfigureModel(model, sqliteShippedInstall);
        model.Entity<PartitionEntity>(e =>
        {
            e.ToTable("Partitions");
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Epoch).IsConcurrencyToken();      // the fence, when it rides in the batch
            e.Property(p => p.Position).IsConcurrencyToken();
            if (UsesRootDueBacklog) e.Property(p => p.Backlog).HasDefaultValue(0).ValueGeneratedNever();
        });
        model.Entity<NodeEntity>(e =>
        {
            e.ToTable("Nodes");
            e.Property(n => n.LeaseUntil).HasDefaultValue(0L); // a membership beat does not acquire a lease
            // MySQL permits a default on TEXT when the default is an expression.
            e.Property(n => n.ReadableStoreSchema).IsRequired().HasDefaultValueSql("('')");
            e.Property(n => n.ReadableMessageProtocol).IsRequired().HasDefaultValueSql("('')");
            e.Property(n => n.ReadableJournalCodec).IsRequired().HasDefaultValueSql("('')");
        });
        model.Entity<InstanceEntity>(e =>
        {
            e.ToTable("Instances");
            if (Database.IsSqlServer()) e.ToTable(t => t.UseSqlOutputClause(false));
            e.Property(i => i.Revision).IsConcurrencyToken();   // every update is WHERE revision = r
            // New physical-provider rows are always active. Omit the known false INSERT value without
            // generated-value readback; retirement UPDATEs retain their normal written predicate.
            var retired=e.Property(i=>i.Retired).HasDefaultValue(false).ValueGeneratedNever();
            retired.Metadata.SetBeforeSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
        });
        model.Entity<MessageEntity>(e =>
        {
            e.ToTable("Messages");
            e.Property(m => m.JobGeneration).HasDefaultValue(0L).ValueGeneratedNever();
            var exactIssued = Database.IsSqlServer() || Database.ProviderName == "MySql.EntityFrameworkCore";
            var key = exactIssued ? e.HasKey(m => new { m.Id, m.InboxScope, m.IssuedWire }) : e.HasKey(m => new { m.Id, m.InboxScope });
            if (exactIssued)
            {
                // Exactly one of Id and IssuedWire carries the wire value. The largest actual SQL Server
                // key is 908 bytes. Ordinary keys retain their database collation and original width.
                e.Property(m => m.IssuedWire).HasColumnType(Database.IsSqlServer() ? "varbinary(900)" : "varbinary(1020)")
                    .HasDefaultValueSql(Database.IsSqlServer() ? "0x" : "X''").ValueGeneratedNever();
            }
            else e.Ignore(m => m.IssuedWire);
            if (Database.IsSqlServer())
            {
                key.IsClustered(false); // nvarchar(450) plus scope exceeds the 900-byte clustered limit
                e.Property(m => m.Id).HasMaxLength(450);
            }
            if (Database.ProviderName == "MySql.EntityFrameworkCore") e.Property(m => m.Id).HasMaxLength(255);
            e.Property(m => m.InboxScope).ValueGeneratedNever();
            e.HasIndex(m => new { m.Partition, m.Seq });
            if (UsesRootDueBacklog)
                e.HasIndex(m => new { m.Partition, m.Due }).HasFilter(Database.IsNpgsql() ? "\"Done\" = false" : "\"Done\" = 0");
            // A target's pending rows in Seq order: the PostgreSQL poll reads each picked target's due rows from its earliest.
            if (UsesRootDueBacklog && Database.IsNpgsql()) e.HasIndex(m => new { m.Partition, m.Target, m.Seq }).HasFilter("\"Done\" = false");
            e.Property(m => m.EventMatch).IsConcurrencyToken();
            e.Property(m => m.Done).IsConcurrencyToken();       // a consumed row must still be there and not done: the count check
            // seq: an identity column on PostgreSQL. SQLite has one writer, so the store assigns max + 1 under the write lock.
            if (Database.IsNpgsql()) e.Property(m => m.Seq).UseIdentityByDefaultColumn();
            else e.Property(m => m.Seq).ValueGeneratedNever();
        });
        model.Entity<SubscriptionEntity>(e =>
        {
            e.ToTable("Subscriptions");
            e.HasKey(s => new { s.Key, s.Instance, s.Wait });
            // Merge with round 3, as ENGINES.md E8: a terminate deletes every wait of its instance. Without an index that
            // statement scans the table, and on InnoDB under REPEATABLE READ locks every row and gap of it.
            e.HasIndex(s => s.Instance);
        });
        model.Entity<EventEntity>(e =>
        {
            e.ToTable("Events");
            e.HasKey(x => new { x.Key, x.Id });
        });
        model.Entity<JournalEntity>(e =>
        {
            e.ToTable("Journal");
            e.HasKey(j => new { j.Partition, j.Position });
            e.HasIndex(j => new { j.Partition, j.Instance });     // a delete removes its instance's rows: E8, as above
        });
        model.Entity<ProjectionEntity>(e =>
        {
            e.ToTable("Projections");
            e.HasKey(p => p.Partition);
            e.Property(p => p.Partition).ValueGeneratedNever();
        });
        model.Entity<ViewEntity>(e =>
        {
            e.ToTable("Views");
            e.HasKey(v => v.Instance);
        });
        Engine.Model(Database, model);      // SQL Server and MySQL: Engines.cs
    }
}

/// <summary>
/// The storage interface on Entity Framework Core, for PostgreSQL and SQLite, and with an <see cref="Engine"/> for SQL Server and MySQL.
/// Since round 5 B the commit is the store's own SQL by default (EfStore.Owned.cs, COMMIT-SQL.md): the fence first, then every
/// row with its count checked, in one command per round trip; <see cref="CommitSql"/> chooses, and
/// <c>CommitSql.EntityFramework</c> keeps the path described here as the reference. On that path a commit is: the fence,
/// checked; then one SaveChanges with everything else; then COMMIT. With the fence in the batch it rides in the SaveChanges as
/// concurrency tokens on epoch and position, which saves a round trip and takes the lease time from this machine's
/// clock instead of the database's. <paramref name="fenceInBatch"/> chooses; null takes the engine's default
/// (<see cref="FenceInBatch"/>).
/// </summary>
public sealed partial class EfStore(Func<KernelDb> create, bool postgres, bool? fenceInBatch = null, bool enableCommitWindow = false) : IKernelStore, IDueBacklogStore, IOwnerPollLookups
{
    public Func<long>? FoundationClock => null;

    /// <summary>
    /// Whether the fence rides in the batch. The default is in the batch on every engine (decided 12 November; SQL Server
    /// 16 November, for the owned commit: ENGINES.md E9; with <c>CommitSql.EntityFramework</c> SQL Server keeps the checked
    /// fence). The checked fence stays selectable.
    /// </summary>
    private bool _windowInstalled;
    public bool PhysicalRetirementAvailable => true;
    public bool SupportsCommitWindow => _windowInstalled;
    public bool SupportsJobTrialClear => _ordinaryRoots is null && Engine is null or SqlServerEngine or MySqlEngine;

    public bool FenceInBatch => fenceInBatch ?? Engine?.FenceInBatchByDefault(OwnedCommit) ?? true;


    /// <summary>MUTATION, for the stress test only: the fence statement loses its epoch and position conditions.</summary>
    public bool Unfenced { get; init; }

    /// <summary>MUTATION, to reproduce ENGINES.md E1 (MONGO.md M5): a definite error is reported as definite even when the fence in the batch did not match.</summary>
    public bool DefiniteBeatsFence { get; init; }

    /// <summary>How often E1 turned a key violation into "the fence matched nothing". For the stress test's report.</summary>
    public int KeyViolationsAsFence => _keyViolationsAsFence;
    private int _keyViolationsAsFence;

    /// <summary>Set for SQL Server and MySQL (with postgres: true, as the database assigns seq there too); null for PostgreSQL and SQLite.</summary>
    public Engine? Engine { get; init; }

    private sealed class GeneratedPollRow : PollRow
    {
        public int? BirthPartition { get; set; }
        public string? BirthTenant { get; set; }
        public string? BirthReference { get; set; }
        public string? BirthFingerprint { get; set; }
        public long? BirthTableOid { get; set; }
    }

    private class PollRow
    {
        public bool SplitEventPayload { get; set; }
        public long? JobGeneration { get; set; }
        public long? InboxScope { get; set; }
        public byte[]? IssuedWire { get; set; }
        public byte[]? EventMatch { get; set; }
        public long Now { get; set; }
        public string? Id { get; set; }
        public long? Seq { get; set; }
        public string? Target { get; set; }
        public string? Kind { get; set; }
        public string? Payload { get; set; }
        public string? Sender { get; set; }
        public string? Start { get; set; }
        public long? Due { get; set; }
        public long? Seen { get; set; }
        public int? Attempts { get; set; }
        public long? Trial { get; set; }
        public long? KeepUntil { get; set; }
        public string? ReplyTo { get; set; }
    }

    // Database time in milliseconds.
    private string Now => Engine is not null ? Engine.Now : postgres ? "(extract(epoch from clock_timestamp()) * 1000)::bigint" : SqliteCommitDialect.MillisecondClock;
    private string False => postgres && Engine is null ? "false" : "0";
    private string Q(string sql) => Engine?.Sql(sql) ?? sql;

    /// <summary>The partition rows, written in one transaction when the database was created.</summary>
    public async ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        if (pinned is null && !db.Database.IsSqlite()) await RequireStoreVersionsAsync(db, cancellationToken);
        return await db.Partitions.CountAsync(cancellationToken);
    }

    /// <summary>
    /// Creates the tables and the partition rows. The number of partitions is fixed here; by default the 1,024 virtual
    /// partitions (K1 slice 7), each with its own fence row, on a server database and on SQLite. Opening a database that
    /// has its rows already checks the count, and refuses another (definite).
    /// </summary>
    public Task CreateAsync(int? partitions = null) => CreateAsync(partitions, sharedDatabase: false);

    /// <summary>
    /// <paramref name="sharedDatabase"/>: the database already holds other modules' tables and none of this store's (#6350).
    /// EnsureCreated creates no table in a database that has any, so the store's tables are created explicitly.
    /// </summary>
    internal async Task CreateAsync(int? partitions, bool sharedDatabase)
    {
        var count = partitions ?? (postgres ? Defaults.ServerPartitions : Defaults.SqlitePartitions);
        await using var db = create();
        RefuseSqliteShippedRuntime(db);
        if (sharedDatabase)
            await db.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>().CreateTablesAsync();
        else
            await db.Database.EnsureCreatedAsync();
        await RequireStoreVersionsAsync(db, CancellationToken.None);
        await PhysicalRetirement.InstallAsync(db, Engine, postgres);
        await InstallJobGenerationGuard(db, CancellationToken.None);
        if (postgres && Engine is null) await db.Database.ExecuteSqlRawAsync(EventInsert.InstallPostgres);
        if (enableCommitWindow)
        {
            if (!postgres || Engine is not null || !FenceInBatch) throw new NotSupportedException("Commit windows require PostgreSQL and the fence in the batch.");
            await db.Database.ExecuteSqlRawAsync(PgCommitWindow.Install);
            _windowInstalled = true;
        }
        if (!postgres && Engine is null)
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS EventActorCounter (CounterId INTEGER PRIMARY KEY, LastIssued INTEGER NOT NULL CHECK(typeof(LastIssued)='integer'));
                INSERT OR IGNORE INTO EventActorCounter VALUES(0,0);
                CREATE TRIGGER IF NOT EXISTS increment_event_actor AFTER INSERT ON Messages
                WHEN NEW.EventMatch IS NOT NULL AND NEW.Start IS NOT NULL BEGIN
                    UPDATE EventActorCounter SET LastIssued=LastIssued+1 WHERE CounterId=0;
                END;
                """);
        if (Engine is SqlServerEngine)
            await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('kernel_event_actor','SO') IS NULL EXEC('CREATE SEQUENCE kernel_event_actor AS BIGINT START WITH 1 NO CYCLE')");
        if (Engine is MySqlEngine mysql)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS EventActorCounter (CounterId INT PRIMARY KEY, LastIssued BIGINT NOT NULL)");
            await db.Database.ExecuteSqlRawAsync("INSERT IGNORE INTO EventActorCounter VALUES(0,0)");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS EventInsertLocks (Bucket INT PRIMARY KEY)");
            await db.Database.ExecuteSqlRawAsync(
                "INSERT IGNORE INTO EventInsertLocks (Bucket) WITH RECURSIVE n AS (SELECT 0 AS i UNION ALL SELECT i+1 FROM n WHERE i<63) SELECT i FROM n");
            await db.Database.ExecuteSqlRawAsync(mysql.Sql(EventInsert.InstallMySql.Replace("CREATE PROCEDURE", "CREATE PROCEDURE IF NOT EXISTS")));
        }
        if (Engine is not null) await Engine.CreatedAsync(db, default);
        // The count is fixed when the database is created: one opened at another count would address partitions with no
        // row, or leave some unserved. Nothing is migrated (K1 slice 7; no data exists before release): recreate it. The
        // rows are written in one SaveChanges, one transaction, so an open cut short leaves all of them or none.
        if (await db.Partitions.CountAsync() is var rows and > 0)
        {
            if (rows != count) throw new StoreException(Failure.Definite, $"The database has {rows} partitions and was opened with {count}. The count is fixed at creation: recreate the database.");
            return;
        }
        db.Partitions.AddRange(Enumerable.Range(0, count).Select(id => new PartitionEntity { Id = id }));
        db.Projections.AddRange(Enumerable.Range(0, count).Select(id => new ProjectionEntity { Partition = id }));
        await db.SaveChangesAsync();
    }

    public async ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        await TakeAsync([partition], node, lease, cancellationToken) is { Taken: [var one] } set ? new Lease(one.Epoch, one.Position, set.Now) : null;

    public async ValueTask<Cluster> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        var now = Engine is not null ? await Engine.HeartbeatAsync(db, node, cancellationToken) : (await db.Database.SqlQueryRaw<long>(
            $"""INSERT INTO "Nodes" ("Id", "SeenAt", {NodeAdvertisement.Columns}) VALUES ({"{0}"}, {Now}, {NodeAdvertisement.Parameters}) ON CONFLICT ("Id") DO UPDATE SET "SeenAt" = excluded."SeenAt", {NodeAdvertisement.Update} RETURNING "SeenAt" AS "Value" """,
            NodeAdvertisement.Arguments(node, messageProtocol: db.RequiredFormat.MessageProtocol)).ToListAsync(cancellationToken))[0];
        var membership = await MembershipAsync(db, now, window, cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
        return membership;
    }

    // The membership reads: the nodes heard within the window, and the free partitions. Under the node lease a partition
    // is free when it has no owner, or its owner's node record is missing or expired.
    private async Task<Cluster> MembershipAsync(KernelDb db, long now, TimeSpan window, CancellationToken cancellationToken)
    {
        var nodes = await db.Nodes.CountAsync(n => n.SeenAt >= now - (long)window.TotalMilliseconds, cancellationToken);
        var free = await db.Partitions.Where(p => p.Owner == null || !db.Nodes.Any(n => n.Id == p.Owner && n.LeaseUntil >= now)).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(cancellationToken);
        return new Cluster(nodes, free, now);
    }

    public async ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        await db.Database.ExecuteSqlRawAsync(Q("""UPDATE "Partitions" SET "Owner" = NULL WHERE "Id" = {0} AND "Epoch" = {1}"""), [partition, epoch], cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
    }

    public ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default)
    {
        var sentAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (batch.PublicationReservation is not null || batch.Turns.Any(turn => turn.FoundationPublicationSequence is not null && !turn.OpensPark))
            return CommitRootPublicationAsync(batch, sentAt, cancellationToken);
        return _ordinaryRoots is { } roots ? CommitWorkerRootAsync(roots, batch, sentAt, cancellationToken)
            : CommitAsync(batch, null, sentAt, cancellationToken);
    }

    private async ValueTask<Committed> CommitAsync(CommitBatch batch, QualifiedRootCheckpoint? root, long sentAt, CancellationToken cancellationToken,
        PinnedCommit? pinned = null)
    {
        if (postgres && Engine is null && (batch.Seen.Concat(batch.Trial).Concat(batch.ClearJobTrials)
            .Concat(batch.Turns.SelectMany(turn => turn.Consumed.Concat(turn.Done).Concat(turn.Held ?? [])))
            .Any(key => key.Match is null && (key.Scope is InboxKey.FoundationOccurrenceScope or RootSelfScope or RootJobScope or RootTimedJobScope)) ||
            batch.Turns.Any(turn => turn.Sent.Any(message => message.InboxKey is { Match: null } key &&
                (key.Scope == InboxKey.FoundationOccurrenceScope || root is null && (key.Scope is RootSelfScope or RootJobScope or RootTimedJobScope))))))
            throw new StoreException(Failure.Definite, "Qualified PostgreSQL inputs require their root checkpoint writer.");
        if (batch.Turns.Any(turn => turn.FoundationRootPublications is not null))
            throw new StoreException(Failure.Definite, "Generated-root event publication requires its qualified writer.");
        if (root is null && batch.Turns.Any(turn => turn.FoundationRootJobCompletion is not null))
            throw new StoreException(Failure.Definite, "Generated-root job completions require the qualified writer.");
        // The ordinary Done mark remains eligible for sweeping. It cannot preserve a Park's kept inputs.
        if (batch.Turns.Any(turn => turn.FoundationKept is not null || turn.FoundationRootParkInputs is not null))
            throw new StoreException(Failure.Definite, "This store does not support retaining Park inputs.");
        StoreBatchRules.Validate(batch,deferUpdateAliases:true,deferInsertAliases:HasActorAliases,ownedSets:OwnedSetsAvailable,
            supportsJobTrialClear:SupportsJobTrialClear, supportsDueBacklog:SupportsDueBacklog);
        // Marker shape uses the canonical row address. A raw update's alternate spelling is
        // authorized separately by the database-column predicate in AliasUpdateGuard.
        var qualification=batch.Turns.Any(t=>t.Row is {} r && t.Instance!=r.Id)
            ? batch with{Turns=batch.Turns.Select(t=>t.Row is {} r?t with{Instance=r.Id}:t).ToArray()}:batch;
        CreationProtocol.RejectUnsupported(qualification, physicalRetirement: true);
        CommitClockFacts.RejectUnsupported(batch);
        // FINDINGS 25.2 (M6): subscriptions are idempotent. The change tracker writes them as rows, so subscribing what is
        // there is a key violation and unsubscribing what is not is a count that does not match. A commit whose first
        // count that does not match is on a wait, or that subscribes anything and fails with a definite error while the
        // fence holds (a key violation may be a wait that is there), is sent once more with its subscriptions as
        // statements that tolerate both: round trips of their own, on that path only.
        if (batch.Window is not null && !SupportsCommitWindow)
            throw new NotSupportedException("This provider cannot enforce the requested commit window.");
        var waits = Waits(batch);
        var careful = false;
        // Both attempts use the original commit-step deadline, including any scoped preparation reads.
        while (true)
        {
            try { return await CommitOnceAsync(batch, waits, careful, sentAt, root, cancellationToken, pinned); }
            catch (RootPreflightFailure error)
            {
                if (!await HoldsAfterFailureAsync(batch, cancellationToken)) return new Committed(false, 0, []);
                throw error.StoreFailure;
            }
            catch (RootMarkPreparationFailure error)
            {
                var cause = error.InnerException!;
                if (cause is not (OperationCanceledException or NotSupportedException) &&
                    Classify(cause) is { Failure: Failure.Definite or Failure.Transient } failure)
                {
                    if (!await HoldsAfterFailureAsync(batch, cancellationToken)) return new Committed(false, 0, []);
                    if (!ReferenceEquals(cause, failure)) throw failure;
                }
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
                throw;
            }
            catch (PostgresException error) when (error.SqlState == PgCommitWindow.Expired)
            {
                throw new StoreException(Failure.WindowExpired, "Database commit window expired.", error);
            }
            catch (OutsideFencedSet outside)
            {
                throw new StoreException(Failure.Definite, outside.Message);      // every fence held; the transaction was rolled back
            }
            catch (DbUpdateConcurrencyException e) when (!careful && e.Entries.Any(x => x.Entity is SubscriptionEntity))
            {
                careful = true;     // the first count that did not match was an unsubscribe; the batch was rolled back whole
            }
            catch (DbUpdateConcurrencyException)
            {
                return new Committed(false, 0, []);     // the fence (in the batch) or a count did not match: either way, reset
            }
            catch(Exception e) when(AliasUpdateGuard.Refused(e))
            {
                return new Committed(false,0,[]); // the transaction was rolled back; no separate fence read is needed
            }
            catch (Exception e)
            {
                var failure = Classify(e);
                // ENGINES.md E1, MONGO.md M5. With the fence in the batch the rows are sent before the fence is checked, so an
                // owner that is behind collides with its successor's rows first and is told "duplicate key" (PK_Journal, or a
                // derived message id). A fence that did not match wins over every other error of the batch: a failure that
                // says the batch did not happen (definite, or a deadlock victim) is reported as such only while the fence
                // still holds, and is "not landed" otherwise. Epoch and position never return to old values, so a fence
                // that holds now held when the batch ran. An unknown outcome stays unknown: the batch may have landed and
                // moved the position itself.
                if (FenceInBatch && !DefiniteBeatsFence && failure.Failure is Failure.Definite or Failure.Transient)
                {
                    if (!await HoldsAfterFailureAsync(batch, cancellationToken))
                    {
                        Interlocked.Increment(ref _keyViolationsAsFence);
                        return new Committed(false, 0, []);
                    }
                }
                // A key violation may be a subscription that is there already; the batch was rolled back whole.
                if (!careful && !OwnedCommit && failure.Failure is Failure.Definite && waits.ContainsValue(true)) { careful = true; continue; }
                throw failure;
            }
        }
    }

    /// <summary>
    /// What the batch leaves of each subscription it names, in the order the in-memory store applies them (a turn's
    /// subscribes, then its unsubscribes): true when it is to be there. So each is written once, however often it is named.
    /// </summary>
    private static Dictionary<(string Key, string Instance, string Wait), bool> Waits(CommitBatch batch)
    {
        var waits = new Dictionary<(string, string, string), bool>();
        foreach (var turn in batch.Turns)
        {
            foreach (var s in turn.Subscribed) waits[(s.Key, s.Instance, s.Wait)] = true;
            foreach (var s in turn.Unsubscribed) waits[(s.Key, s.Instance, s.Wait)] = false;
        }
        return waits;
    }

    private async Task<Committed> CommitOnceAsync(CommitBatch batch, Dictionary<(string Key, string Instance, string Wait), bool> waits, bool careful, long sentAt, QualifiedRootCheckpoint? root, CancellationToken cancellationToken, PinnedCommit? pinned = null)
    {
        if (OwnedCommit && pinned is not null)
        {
            // The caller's transaction outlives this call. Release it at once when the commit fails, so the handling of
            // the failure does not run beside an aborted transaction that still holds its locks and its connection.
            try
            {
                var committed = await CommitOwnedAsync(batch, waits, sentAt, root, cancellationToken, pinned: pinned);
                if (!committed.Landed) await pinned.Release();
                return committed;
            }
            catch
            {
                await pinned.Release();
                throw;
            }
        }
        if (OwnedCommit) return await CommitOwnedAsync(batch, waits, sentAt, root, cancellationToken);      // EfStore.Owned.cs
        await using var db = create();
        if (root is not null) await CheckRootBeforeWriteAsync(root, db, cancellationToken);
        foreach(var turn in batch.Turns.Where(t=>t.Row is {} r && t.Instance!=r.Id))
        {
            db.AliasGuards.Add(turn.Row!.Id,turn.Instance);
            if(turn.Expected is null)db.InsertAliasGuards.Add(turn.Row.Id);
        }
        db.Database.AutoSavepointsEnabled = false;      // ENGINES.md E4: SAVEPOINT and RELEASE were two more round trips per commit on PostgreSQL
        await using var transaction = await (Engine?.BeginAsync(db, cancellationToken) ?? db.Database.BeginTransactionAsync(cancellationToken));
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        var marker = db.Database.IsNpgsql() && (db.UsesRootParkOpening || root is not null && db.UsesRootRetirement)
            ? await PinRootNamespaceForCommitAsync(db, batch, cancellationToken) : null;
        (batch, root, var retentionRefusals) = await BindRetentionPoliciesAsync(db, batch, root, marker, cancellationToken);
        var now = 0L;
        if (FenceInBatch)
        {
            // MUTATION (Unfenced): the tokens are what the row says now, not what this owner believes, so the check always passes.
            var (tokenEpoch, tokenPosition) = (batch.Epoch, batch.Position);
            if (Unfenced)
            {
                var current = await db.Partitions.AsNoTracking().SingleAsync(p => p.Id == batch.Partition, cancellationToken);
                (tokenEpoch, tokenPosition) = (current.Epoch, current.Position);
            }
            var fence = db.Attach(new PartitionEntity { Id = batch.Partition, Epoch = tokenEpoch, Position = tokenPosition }).Entity;
            if (batch.Window is { } window)
            {
                fence.WindowStart = window.FromInclusive;
                fence.WindowEnd = window.UntilExclusive;
                db.Entry(fence).Property(p => p.WindowStart).IsModified = true;
                db.Entry(fence).Property(p => p.WindowEnd).IsModified = true;
            }
            fence.Position = batch.Position + batch.Positions;
            db.Entry(fence).Property(p => p.Position).IsModified = true;     // a fence must still lock and count the row when k = 0
        }
        else if (Engine is not null)
        {
            if (await Engine.FenceAsync(db, batch, Unfenced, cancellationToken) is not { } at) return new Committed(false, 0, []);
            now = at;
        }
        else
        {
            // Statement 1, and the check that it changed exactly one row before anything else is sent.
            // The node lease renews nothing here: the unchanged update still locks the row and is counted.
            var fence = await db.Database.SqlQueryRaw<long>(
                $"""UPDATE "Partitions" SET "Position" = {"{0}"} WHERE "Id" = {"{1}"} AND ("Epoch" = {"{2}"} AND "Position" = {"{3}"} OR {(Unfenced ? "1 = 1" : "1 = 0")}) RETURNING {Now} AS "Value" """,
                [batch.Position + batch.Positions, batch.Partition, batch.Epoch, batch.Position]).ToListAsync(cancellationToken);
            if (fence.Count != 1) return new Committed(false, 0, []);       // disposing the transaction rolls it back
            now = fence[0];
        }

        var sends = batch.Turns.Sum(s => s.Sent.Count);
        var seq = postgres || sends == 0 ? 0 : await db.Database.SqlQueryRaw<long>("""SELECT COALESCE(MAX("Seq"), 0) AS "Value" FROM "Messages" """).SingleAsync(cancellationToken);

        var (position, sent) = (batch.Position, new List<MessageEntity>());
        foreach (var turn in batch.Turns)
        {
            // An ended instance: its row at the expected revision, in the batch, so a revision that does not match is a
            // count that does not match (not landed), as for an update. Its journal rows go after the batch, below.
            if (turn.Delete && turn.Row is not { Retired: true }) db.Attach(new InstanceEntity { Id = turn.Instance, Revision = turn.Expected!.Value }).State = EntityState.Deleted;
            if (turn.Row is { } row)
            {
                var entity = new InstanceEntity
                {
                    Id = row.Id, Partition = batch.Partition, Model = row.Model, Definition = row.Definition, Status = row.Status,
                    State = StoredState.Encode(row), Jobs = row.Jobs, NextJobGeneration = row.NextJobGeneration, CustomHandles = row.CustomHandles, Revision = row.Revision, Parent = row.Parent, Fault = row.Fault, History = row.History, Suspended = row.Suspended, Children = row.Children, StateVersion = row.StateVersion, Retired = row.Retired,
                };
                if (turn.Expected is not { } expected) db.Add(entity);
                else
                {
                    var entry = db.Update(entity);
                    entry.Property(i => i.Revision).OriginalValue = expected;
                }
            }
            foreach (var id in turn.Consumed) db.Remove(MailKey(id));
            foreach (var id in turn.Done) db.Attach(MailKey(id)).Entity.Done = true;
            foreach (var id in turn.Held ?? [])     // its turn ran: no longer on trial
                db.Attach(MailKey(id)).Property(m => m.Trial).IsModified = true;
            foreach (var message in turn.Sent)
            {
                var entity = ToEntity(message, batch.HandsOver(message) && message.Target.Partition == batch.Partition ? batch.Epoch : 0, postgres ? 0 : ++seq);
                entity.SendOrdinal = sent.Count;
                sent.Add(entity);
                db.Add(entity);
            }
            if (turn.Journal is not null)
            {
                position++;
                if (root?.WritesJournal(turn.Instance) != true)
                    db.Add(new JournalEntity { Partition = batch.Partition, Position = position, Instance = turn.Instance, Revision = turn.Delete ? -1 : root?.RevisionFor(turn.Instance) ?? turn.Row?.Revision ?? 0, Entries = turn.Journal });
            }
        }
        if (!careful)
            foreach (var ((key, instance, wait), there) in waits)
                if (there) db.Add(new SubscriptionEntity { Key = key, Instance = instance, Wait = wait, Partition = batch.Partition });
                else db.Remove(new SubscriptionEntity { Key = key, Instance = instance, Wait = wait });
        foreach (var id in batch.Seen)
            db.Attach(MailKey(id, seen: batch.Epoch)).Property(m => m.Seen).IsModified = true;
        foreach (var id in batch.Trial)
        {
            var tried = db.Attach(MailKey(id, seen: batch.Epoch, trial: batch.Epoch));
            (tried.Property(m => m.Seen).IsModified, tried.Property(m => m.Trial).IsModified) = (true, true);
        }

        await db.SaveChangesAsync(cancellationToken);       // one batch; EF checks every affected-row count
        if(db.AliasGuards.Keys.Any(id=>!db.GuardedAliases.Contains(id)))
            throw new StoreException(Failure.Definite,"Unsupported aliased update SQL shape.");

        // The careful path: each wait as a statement of its own, after the batch, for the reason the deletes below are.
        if (careful)
            foreach (var ((key, instance, wait), there) in waits)
                await db.Database.ExecuteSqlRawAsync(there ? Engine?.SubscribeIfAbsent ?? SubscribeIfAbsent : Q(Unsubscribing), [key, instance, wait, batch.Partition], cancellationToken);

        // Merge with round 3: the set-based deletes of a terminate and a delete have no keys to track, so they are
        // statements of their own, one round trip each and only in a commit that has them. They come after the batch,
        // so that with the fence in the batch they run only once the fence has held (E1: a stale owner is told "not
        // landed" before it touches anything else), and with either fence they lock after the partition row (E9).
        foreach (var turn in batch.Turns)
        {
            if (turn.Unsubscribe)       // ended by force: its waits go, whatever they are
                await db.Database.ExecuteSqlRawAsync(Q("""DELETE FROM "Subscriptions" WHERE "Instance" = {0}"""), [turn.Instance], cancellationToken);
            if (turn.Delete)
                await db.Database.ExecuteSqlRawAsync(Q("""DELETE FROM "Journal" WHERE "Partition" = {0} AND "Instance" = {1} AND "Revision" > 0"""), [batch.Partition, turn.Instance], cancellationToken);
        }
        if (batch.ClearJobTrials.Count != 0 && !await ClearJobTrialsAsync(db, batch, cancellationToken))
            return new Committed(false, 0, []);
        if (root is not null && !await root.BindCheckpointAsync(db, cancellationToken)) return new Committed(false, 0, []);
        if (PastCommitStep(sentAt, batch)) return new Committed(false, 0, []);      // disposing the transaction rolls it back
        await transaction.CommitAsync(cancellationToken);
        return new Committed(true, now, sent.Select(m => m.Seq).ToList())
        {
            RetiredReplies = db.RetiredReplies ?? [], RetentionRefusals = retentionRefusals
        };
    }

    // The careful path's statements on PostgreSQL and SQLite ({0} key, {1} instance, {2} wait, {3} partition). Only the
    // partition's owner writes its instances' waits, under the fence, so nothing else writes these rows meanwhile.
    private const string SubscribeIfAbsent = """INSERT INTO "Subscriptions" ("Key", "Instance", "Wait", "Partition") VALUES ({0}, {1}, {2}, {3}) ON CONFLICT DO NOTHING""";
    private const string Unsubscribing = """DELETE FROM "Subscriptions" WHERE "Key" = {0} AND "Instance" = {1} AND "Wait" = {2} AND "Partition" = {3}""";

    private sealed class RootPreflightFailure(StoreException failure) : Exception(failure.Message, failure)
    {
        internal StoreException StoreFailure { get; } = failure;
    }

    private sealed class RootMarkPreparationFailure(Exception cause) : Exception(cause.Message, cause);

    private async ValueTask CheckRootBeforeWriteAsync(QualifiedRootCheckpoint root, KernelDb db, CancellationToken cancellationToken)
    {
        try { await root.CheckBeforeWriteAsync(db, cancellationToken); }
        catch (Exception error) when (error is not OperationCanceledException &&
            Classify(error) is { Failure: Failure.Definite or Failure.Transient } failure)
        {
            // Preflight runs before either writer can test the fence.
            throw new RootPreflightFailure(failure);
        }
    }

    private async Task<uint?> PinRootNamespaceForCommitAsync(KernelDb db, CommitBatch batch, CancellationToken cancellationToken,
        bool sharedInline = false)
    {
        try
        {
            var writesJournal = db.UsesRootSequencedJournal && batch.Turns.Any(turn => turn.Journal is not null);
            if (sharedInline)
                db.SharedInlineCommitSource = await PostgresRootAdmission.PinSharedInlineCommitSourceAsync(db, writesJournal, cancellationToken);
            db.RootCommitMarker = db.SharedInlineCommitSource?.Physical.Marker ??
                await PostgresRootAdmission.PinRootCommitNamespaceAsync(db, writesJournal, cancellationToken);
            return db.RootCommitMarker;
        }
        catch (Exception error) when (error is not OperationCanceledException &&
            Classify(error) is { Failure: Failure.Definite or Failure.Transient } failure)
        {
            throw new RootPreflightFailure(failure);
        }
    }

    private async Task<bool> HoldsAfterFailureAsync(CommitBatch batch, CancellationToken cancellationToken)
    {
        try { return await HoldsAsync(batch, cancellationToken); }
        catch (Exception check) { throw new StoreException(Failure.Unknown, "the fence could not be read after a failed commit: " + check.Message, check); }
    }

    /// <summary>Whether every fence of the batch still holds: one read over its k rows.</summary>
    private async Task<bool> HoldsAsync(CommitBatch batch, CancellationToken cancellationToken)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        var fenced = batch.Fenced;
        var ids = fenced.Select(f => f.Partition).ToList();
        var rows = await db.Partitions.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new PartitionFence(p.Id, p.Epoch, p.Position)).ToListAsync(cancellationToken);
        return fenced.All(rows.Contains);
    }

    public async ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        return await PollOneAsync(db, partition, epoch, horizon, limit, cancellationToken);
    }

    private async ValueTask<Polled> PollOneAsync(KernelDb db, int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken)
    {
        // A plain read. The left join returns database time even when no message does.
        var sql = PollSql(db);
        // The PostgreSQL set poll takes its partitions and epochs as arrays (PostgresPollPartitions).
        object at = PostgresSetPoll(db) ? new[] { partition } : partition, epochs = PostgresSetPoll(db) ? new[] { epoch } : epoch;
        if (_ordinaryRoots is { } root)
        {
            if (!root.Includes(partition)) throw new InvalidOperationException("The root belongs to another partition.");
            if (root.Discover)
            {
                object[] args = [at, epochs, (long)horizon.TotalMilliseconds, limit];
                if (SamplesAuthoredCohortWithholding(db))
                {
                    var (actors, revisions) = await ReadWithheldCohortsAsync(db, [new(partition, epoch, 0)], limit, cancellationToken);
                    args = db.UsesSqliteRootRuntime ? [.. args, SqliteCohortDecisions(actors, revisions)] : [.. args, actors, revisions];
                }
                await UseGenericPollPlanAsync(db, cancellationToken);
                var page = await db.Database.SqlQueryRaw<GeneratedPollRow>(sql, args).ToListAsync(cancellationToken);
                var result = ToGeneratedPoll(page, root, db);
                return await WithRootParkFactsAsync(db, result, cancellationToken);
            }
            return await WithRootParkFactsAsync(db, ToPolled(await db.Database.SqlQueryRaw<PollRow>(sql, at, epochs, (long)horizon.TotalMilliseconds, limit, root.Actors).ToListAsync(cancellationToken), root, db), cancellationToken);
        }
        return ToPolled(await db.Database.SqlQueryRaw<PollRow>(sql, at, epochs, (long)horizon.TotalMilliseconds, limit).ToListAsync(cancellationToken));
    }

    // The poll, with {0} partition, {1} epoch, {2} horizon in milliseconds and {3} limit.
    private string RootInputScopes => $"{InboxKey.FoundationOccurrenceScope}, {RootSelfScope}" +
        (RootTimedJobSettlementEnabled ? $", {RootTimedJobScope}" : RootJobsEnabled ? $", {RootJobScope}" : "");
    private string RootPollFilter(KernelDb db) => _ordinaryRoots is null ? "" :
        db.UsesSqliteRootRuntime ? SqlitePollFilter(db) :
        (_ordinaryRoots.Discover ? "" : """ AND m."Target" = ANY({4})""") + $"""
             AND m."EventMatch" IS NULL
             {(db.UsesRootOperatorProtocol ? PostgresOperatorPollFilter(db) : "")}
             {(db.UsesRootChildren && _ordinaryRoots.Discover ? RootChildCascadePollFilter : "")}
             AND (m."InboxScope" = 0 OR (m."InboxScope" IN ({RootInputScopes}) AND EXISTS (
                 SELECT 1 FROM "Instances" i JOIN "FoundationRootBirths" life
                     ON life."Actor" = i."Id" AND life."Partition" = i."Partition" AND life."Creation" = 1
                     AND life."Tenant" = i."FoundationTenant" AND life."Reference" = i."FoundationReference"
                 WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" AND NOT i."Retired"
                   {(WithholdsParkInputs(db) ? """AND (i."FoundationParkAt" IS NULL OR m."InboxScope" = -4 AND m."Id" LIKE 'operator/%')"""
                       : db.UsesRootParkOpening && !db.UsesRootParkArrivals ? """AND i."FoundationParkAt" IS NULL"""
                       : ClearsParkInPages(db) ? RootClearingInputFilter : "")}
                   {(db.UsesRootComposedParkRecovery ? $"""
                     AND (i."FoundationParkAt" IS NULL OR m."InboxScope" IN ({ParkInputScopes(db)}) AND (m."ReplyTo" IS NULL OR m."Id" LIKE 'operator/%'))
                     """ : "")}
                   {(db.UsesRootChildren ? "AND " + RootChildParkInputs("m", "i") : "")}
                   {RootPollCohortFilter(db)})))
            """;
    private string PostgresOperatorPollFilter(KernelDb db)
    {
        var filter = db.UsesRootComposedParkRecovery ? WithReleasedCohort(RootClearingOperatorPollFilter)
            .Replace("/*held-park-predecessor*/", """
                AND (target."FoundationParkAt" IS NULL OR prior."ReplyTo" IS NULL OR prior."Id" LIKE 'operator/%')
                /*root-child-prior*/
                """, StringComparison.Ordinal)
            .Replace("/*root-child-prior*/", db.UsesRootChildren
                ? "AND " + RootChildParkInputs("prior", "target") : "", StringComparison.Ordinal)
            : db.UsesRootParkRecovery ? RootRecoveryOperatorPollFilter
            : WithholdsParkInputs(db) ? RootParkedOperatorPollFilter : ClearsParkInPages(db) ? RootClearingOperatorPollFilter
            : RootOperatorPollFilter;
        filter = filter.Replace("/*root-child-cascade*/", db.UsesRootChildren ? RootChildPriorityPoll : "", StringComparison.Ordinal);
        // A running actor can withhold even when the physical suspension flag is clear. Offer the first due operator
        // beside earlier ordinary inputs so the owner can choose from its committed header.
        filter = filter.Replace("/*root-self-predecessor*/",
            db.UsesRootPrivateParkInputs ? $", {RootSelfScope}" : "", StringComparison.Ordinal);
        return _ordinaryRoots?.AuthoredWithholds is null ? filter : filter.Replace("/*authored-withholding*/",
            $"""AND (target."Status" <> {(int)InstanceStatus.Running} OR prior."Id" LIKE 'operator/%')""", StringComparison.Ordinal);
    }

    // Commands are exposed only when database time makes them due. On a suspended root the
    // first due command can pass withheld ordinary inputs. Running roots first clear their ready FIFO prefix.
    private static readonly string RootOperatorPollTemplate = $"""
         AND (m."InboxScope" = 0 OR /*root-child-cascade*/ EXISTS (
             SELECT 1 FROM "Instances" target
             WHERE target."Id" = m."Target" AND target."Partition" = m."Partition"
               AND (CASE WHEN m."Id" LIKE 'operator/%' THEN
                   m."Due" <= t.now AND NOT EXISTS (
                       SELECT 1 FROM "Messages" prior
                       WHERE prior."Partition" = m."Partition" AND prior."Target" = m."Target" AND prior."Seq" < m."Seq"
                         AND prior."InboxScope" IN ({InboxKey.FoundationOccurrenceScope}/*root-self-predecessor*/) AND prior."EventMatch" IS NULL
                         AND NOT prior."Done" AND prior."Due" <= t.now
                         /*earlier-command-input*/
                         /*authored-withholding*/
                         /*withheld-prior*/
                         /*held-park-predecessor*/)
                   ELSE (NOT target."Suspended" OR target."Status" <> {(int)InstanceStatus.Running}) AND (/*released-cohort*/ NOT EXISTS (
                       SELECT 1 FROM "Messages" op
                       WHERE op."Partition" = m."Partition" AND op."Target" = m."Target" AND op."Seq" < m."Seq"
                         AND op."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND op."Id" LIKE 'operator/%'
                         AND op."EventMatch" IS NULL AND NOT op."Done" AND op."Due" <= t.now /*supported-operator*/))
                   END)))
        """;
    private static readonly string RootOperatorPollFilter = RootOperatorPollTemplate
        .Replace("/*earlier-command-input*/",
            $"""AND (NOT target."Suspended" OR target."Status" <> {(int)InstanceStatus.Running} OR prior."Id" LIKE 'operator/%')""",
            StringComparison.Ordinal)
        .Replace(" /*supported-operator*/", "", StringComparison.Ordinal);

    // SQLite exposes due controls alongside ready ordinary inputs so the actor's withholding rule can decide.
    // The owned transaction still checks the appropriate FIFO before it consumes the command.
    private static readonly string SqliteRootPollFilter = SqliteRootPoll(includeParkArrivals: false, recovery: false);
    private static readonly string SqliteParkArrivalsPollFilter = SqliteRootPoll(includeParkArrivals: true, recovery: false);
    private static readonly string SqliteParkRecoveryPollFilter = SqliteRootPoll(includeParkArrivals: true, recovery: true);
    private static readonly string SqliteAuthoredParkRecoveryPollFilter = SqliteRootPoll(includeParkArrivals: true, recovery: true, authoredCohort: true);

    private string SqlitePollFilter(KernelDb db) => WithParkInputScopes(db,
        (SamplesAuthoredCohortWithholding(db) ? SqliteAuthoredParkRecoveryPollFilter
            : db.UsesRootParkRecovery ? SqliteParkRecoveryPollFilter
            : db.UsesRootParkArrivals ? SqliteParkArrivalsPollFilter : SqliteRootPollFilter)
        .Replace("/*root-self-scope*/", RootSelfIssuer is not null ? $", {RootSelfScope}" : "", StringComparison.Ordinal)
        .Replace("/*root-self-predecessor*/", db.UsesRootPrivateParkInputs ? $", {RootSelfScope}" : "", StringComparison.Ordinal)
        .Replace("/*root-child-cascade*/", db.UsesRootChildren ? RootChildPriorityPoll : "", StringComparison.Ordinal)
        .Replace("/*root-child-visible*/", db.UsesRootChildren ? $"AND {RootChildParkInputs("m", "i")}" : "", StringComparison.Ordinal)
        .Replace("/*root-child-ledger*/", db.UsesRootChildren ? RootChildCascadePollFilter : "", StringComparison.Ordinal)
        .Replace("/*root-child-prior*/", db.UsesRootChildren ? $"AND {RootChildParkInputs("prior", "target")}" : "", StringComparison.Ordinal));

    private static string SqliteRootPoll(bool includeParkArrivals, bool recovery, bool authoredCohort = false) =>
        (recovery ? WithReleasedCohort(RootOperatorPollTemplate) : RootOperatorPollTemplate)
        .Replace("LIKE 'operator/%'", "GLOB 'operator/*'", StringComparison.Ordinal)
        .Replace("/*earlier-command-input*/", includeParkArrivals
            ? $"""
              AND (target."FoundationParkAt" IS NOT NULL AND target."FoundationParkClearing" IS NULL AND prior."ReplyTo" IS NULL
                  AND prior."Id" NOT GLOB 'operator/*' OR ({SqliteSupportedOperator("prior.", recovery)}))
              /*root-child-prior*/
              """
            : "AND " + SqliteSupportedOperator("prior."), StringComparison.Ordinal)
        .Replace("/*supported-operator*/", "AND " + SqliteSupportedOperator("op.", recovery), StringComparison.Ordinal) +
        SqliteRootPollScope(includeParkArrivals, recovery, authoredCohort);
    // A parked root without Park arrivals withholds its ordinary inputs, so only an earlier operator row holds a command back.
    // A held command admitted before the Park opened passes too: the owner refuses it there and answers its caller.
    private static bool WithholdsParkInputs(KernelDb db) => db.UsesRootParkedOperators && !db.UsesRootParkArrivals;
    private static readonly string RootParkedOperatorPollFilter = RootOperatorPollFilter.Replace("/*withheld-prior*/",
        """AND (target."FoundationParkAt" IS NULL OR prior."Id" LIKE 'operator/%')""", StringComparison.Ordinal);
    // S5b-2: while a parked root's Park is being cleared it receives only operator rows (its clearing's controls among them),
    // so nothing is kept mid-clearing; every other input stays pending in Seq order and, after the end, settles as Ended.
    // Without Park arrivals a parked root already withholds them. The standalone recovery profile admits only Recover.
    private static bool ClearsParkInPages(KernelDb db) => db.UsesRootParkedOperators && db.UsesRootParkArrivals &&
        (!db.UsesRootParkRecovery || db.UsesRootComposedParkRecovery);
    private const string RootClearingInputFilter = """AND (i."FoundationParkClearing" IS NULL OR m."InboxScope" = -4 AND m."Id" LIKE 'operator/%')""";
    private static readonly string RootClearingOperatorPollFilter = RootOperatorPollFilter.Replace("/*withheld-prior*/",
        """AND (target."FoundationParkClearing" IS NULL OR prior."Id" LIKE 'operator/%')""", StringComparison.Ordinal);
    // A released row of the root's current generation goes before every control: an earlier operator row waits for the cohort.
    private static readonly string RootRecoveryOperatorPollFilter = WithReleasedCohort(RootOperatorPollFilter);
    private static string WithReleasedCohort(string filter) => filter.Replace("/*released-cohort*/",
        """m."FoundationReleasedBy" = target."FoundationParkGeneration" OR """, StringComparison.Ordinal);
    private string PollBirthColumns => _ordinaryRoots is { Discover: true }
        ? """, b."Partition" AS "BirthPartition", b."Tenant" AS "BirthTenant", b."Reference" AS "BirthReference", b."Fingerprint" AS "BirthFingerprint" """
            + (postgres ? """, b.tableoid::bigint AS "BirthTableOid" """ : """, NULL AS "BirthTableOid" """)
        : "";
    private string PollMessages(KernelDb db) => _ordinaryRoots is { Discover: true }
        ? $"""
           ({RootInboxSource} m {(db.UsesRootPagedPublicEvents ? "LEFT " : "")}JOIN "FoundationRootBirths" b ON b."Actor" = m."Target" AND b."Partition" = m."Partition"
              AND b."Creation" = 1 AND m."EventMatch" IS NULL
              AND ((m."InboxScope" = 0 AND m."Id" = b."Creator") OR m."InboxScope" IN ({RootInputScopes})))
           """
        : RootInboxSource + " m";

    private string PollQualifiedInputs(KernelDb db)
    {
        var rootInputs = RootPollFilter(db);
        return db.UsesRootPagedPublicEvents && _ordinaryRoots is { Discover: true }
            ? $"""
                AND ((m."InboxScope" = {RootPublicEventTicket.Scope} AND m."Kind" = '{Kinds.Publish}' AND m."EventMatch" IS NULL)
                     OR (b."Actor" IS NOT NULL {rootInputs}))
                """
            : rootInputs;
    }
    internal const string RootClockMilliseconds = "floor(extract(epoch from clock_timestamp()) * 1000)::bigint";
    // Only PostgreSQL profiles with the private body column can have split historical event payloads.
    // CASE avoids inspecting row content except for the single shared numeric event slot.
    private string PollSplitEventPayload => postgres && _ordinaryRoots is null
        ? $"""CASE WHEN m."InboxScope" = {RootSelfScope} AND m."EventMatch" IS NOT NULL THEN to_jsonb(m)->>'FoundationSelfContent' IS NOT NULL ELSE FALSE END"""
        : False;
    // The poll's clock on PostgreSQL: the statement's start, which the planner may evaluate while it plans. Under the
    // volatile clock_timestamp() it cannot, and takes a third of the not-done rows as due: the estimate then grows with
    // every waiting timer, and past jit_above_cost each poll is JIT-compiled (#6485), while it reads only due rows. The
    // worker takes the poll's time as a lower bound of the database's (Observe), which the statement's start is.
    private string PollClock(KernelDb db) => !postgres ? Now
        : db.UsesRootOperatorProtocol || RootTimedJobSettlementEnabled || RootSelfIssuer is { SupportsTimers: true }
            ? "floor(extract(epoch from statement_timestamp()) * 1000)::bigint"
            : "(extract(epoch from statement_timestamp()) * 1000)::bigint";
    private string PollColumns => $"""
        m."Id", NULL AS "IssuedWire", m."InboxScope", m."EventMatch", m."Seq", m."Target", m."Kind", m."Payload", m."Sender", m."Start", m."Due", m."Seen", m."Attempts", m."Trial", m."KeepUntil", m."ReplyTo", m."JobGeneration", {PollSplitEventPayload} AS "SplitEventPayload"{PollBirthColumns}
        """;

    // The owned partitions of the PostgreSQL poll and their epochs, two array parameters ({0} and {1}) for one partition
    // as for an owned set. So every owner's poll is one statement text, which Npgsql prepares once per connection: with
    // the sets written into the text, each owner's poll was its own statement, rarely prepared, and nearly every poll
    // was planned again (7.5 ms each against 0.2 ms of execution; #6485).
    private const string PostgresPollPartitions = "{0}::integer[], {1}::bigint[]";

    private bool PostgresSetPoll(KernelDb db) => Engine is null && postgres && db.UsesRootDueBacklog;

    // The set poll keeps its generic plan in the pinned root transaction it runs in. In plan_cache_mode auto, PostgreSQL
    // planned it again on most executions: its generic estimate (about 2,000) is above its custom one (about 900), though
    // pg-root-poll-plan shows both read the same rows and pages. Planning it took 7.5 ms against 0.2 ms of execution (#6485).
    // The setting is local to the transaction, which ends with the poll's reads.
    private async Task UseGenericPollPlanAsync(KernelDb db, CancellationToken cancellationToken)
    {
        if (PostgresSetPoll(db) && db.Database.CurrentTransaction is not null)
            await db.Database.ExecuteSqlRawAsync("SELECT " + PostgresRootAdmission.GenericPlans, cancellationToken);
    }

    private string PollSql(KernelDb db) => Engine?.Poll ?? (PostgresSetPoll(db) ? PostgresPollSql(db) :
        $"""
         SELECT t.now AS "Now", {PollColumns}
         FROM (SELECT {PollClock(db)} AS now) t
         LEFT JOIN {PollMessages(db)} ON m."Partition" = {"{0}"} AND m."Seen" < {"{1}"} AND m."Done" = {False} AND m."Due" <= t.now + {"{2}"} {PollQualifiedInputs(db)}
         ORDER BY m."Seq" LIMIT {"{3}"}
         """);

    // The page's columns over the lateral page: an empty poll still answers one row with the time, and its event
    // payload flag is false as in the plain poll.
    private string PageColumns => string.Join(", ",
        new[] { "Id", "IssuedWire", "InboxScope", "EventMatch", "Seq", "Target", "Kind", "Payload", "Sender", "Start", "Due", "Seen",
                "Attempts", "Trial", "KeepUntil", "ReplyTo", "JobGeneration" }
            .Concat(_ordinaryRoots is { Discover: true } ? ["BirthPartition", "BirthTenant", "BirthReference", "BirthFingerprint", "BirthTableOid"] : [])
            .Select(column => $"page.\"{column}\"")
            .Append("""COALESCE(page."SplitEventPayload", FALSE) AS "SplitEventPayload" """));

    // #6485: on PostgreSQL profiles with the due-backlog index, the rows the poll reads grow with its page, the due rows it
    // skips (seen this epoch or filtered out) and its targets' earlier pending rows, not with the due backlog: sorting every due row by Seq filtered
    // and sorted the whole backlog on each poll, and behind 200,000 due timers each poll took seconds. The poll first picks
    // the targets to read. Rows sent without a delay (Due 0) pick theirs first in, first out by Seq across the owned set
    // (PARTITIONS.md, fairness); delayed rows that have come due pick theirs per owned partition in due order on
    // IX_Messages_Partition_Due, from a random start partition so a backlog in one does not keep the others waiting, and
    // the reads stop once a page of rows is found. Each picked target then gives its due rows in Seq order on
    // IX_Messages_Partition_Target_Seq, so a target's rows in a page are a Seq prefix of its due rows, as the settled read
    // of its turn requires, and its earliest due row is always among them. The page comes back in Seq order.
    private string PostgresPollSql(KernelDb db) => $"""
         WITH owned AS MATERIALIZED (
             SELECT f.p, f.e, f.o FROM unnest({PostgresPollPartitions}) WITH ORDINALITY AS f(p, e, o)),
         start AS MATERIALIZED (SELECT 1 + floor(random() * (SELECT count(*) FROM owned))::bigint AS k),
         t AS NOT MATERIALIZED (SELECT {PollClock(db)} AS now),
         due AS MATERIALIZED (
             (SELECT m."Partition" AS p, m."Target" AS target
              FROM t, owned o, {PollMessages(db)}
              WHERE m."Partition" = o.p AND m."Seen" < o.e AND m."Done" = {False} AND m."Due" <= 0 {PollQualifiedInputs(db)}
              ORDER BY m."Seq" LIMIT {"{3}"})
             UNION ALL
             (SELECT timers.* FROM t, (SELECT owned.p, owned.e FROM owned, start ORDER BY owned.o < start.k, owned.o) f
              CROSS JOIN LATERAL (
                  SELECT m."Partition" AS p, m."Target" AS target
                  FROM {PollMessages(db)}
                  WHERE m."Partition" = f.p AND m."Seen" < f.e AND m."Done" = {False} AND m."Due" > 0 AND m."Due" <= t.now + {"{2}"} {PollQualifiedInputs(db)}
                  ORDER BY m."Due" LIMIT {"{3}"}) timers
              LIMIT {"{3}"})),
         page AS (
             SELECT found.* FROM (SELECT DISTINCT p, target FROM due) d JOIN owned o ON o.p = d.p
             CROSS JOIN LATERAL (
                 SELECT {PollColumns}
                 FROM t, {PollMessages(db)}
                 WHERE m."Partition" = d.p AND m."Target" = d.target AND m."Seen" < o.e AND m."Done" = {False}
                     AND m."Due" <= t.now + {"{2}"} {PollQualifiedInputs(db)}
                 ORDER BY m."Seq" LIMIT {"{3}"}) found
             ORDER BY found."Seq" LIMIT {"{3}"})
         SELECT t.now AS "Now", {PageColumns}
         FROM t LEFT JOIN page ON TRUE
         ORDER BY page."Seq"
         """;

    private Polled ToGeneratedPoll(IReadOnlyList<GeneratedPollRow> page, WorkerRoots scope, KernelDb db)
    {
        var found = page.Where(r => r.Target is not null && !IsRootPublicationPollRow(db, r)).Select(r =>
            new WorkerRoot(r.BirthTenant!, r.BirthReference!, r.Target!, r.BirthPartition!.Value, r.BirthFingerprint!)).Distinct().ToArray();
        return ToPolled(page, new(scope.FixedPartition, found), db);
    }

    private static bool IsRootPublicationPollRow(KernelDb? db, PollRow row) => db?.UsesRootPagedPublicEvents == true &&
        row.InboxScope is { } scope && RootPublicEventTicket.IsStored(scope, row.Kind);

    private Polled ToPolled(IReadOnlyList<PollRow> rows, WorkerRoots? bindings = null, KernelDb? db = null)
    {
        var messages = rows.Where(r => r.Id is not null).Select(r =>
        {
            if (r.SplitEventPayload) throw SplitEventPayload();
            if (bindings is not null && IsRootPublicationPollRow(db, r))
            {
                var address = new InstanceRef(r.Target!);
                var ticket = RootPublicEventTicket.Decode(new MessageEntity
                {
                    Id = r.Id!, InboxScope = r.InboxScope!.Value, Target = address.Id, Partition = address.Partition,
                    Kind = r.Kind!, Start = r.Start, Payload = r.Payload, Sender = r.Sender, Due = r.Due!.Value,
                    ReplyTo = r.ReplyTo, KeepUntil = r.KeepUntil, JobGeneration = r.JobGeneration!.Value
                });
                return new Stored(ticket.ToMessage(), r.Seq!.Value, r.Seen!.Value, r.Attempts!.Value, r.Trial!.Value);
            }
            var key = new InboxKey(r.Id!, r.InboxScope!.Value, r.EventMatch is null ? null : System.Text.Encoding.UTF8.GetString(r.EventMatch));
            if (Engine is null) key = IssuedMailKey.FromTextKey(key);
            else if (r.IssuedWire is { Length: > 0 } wire) key = key with { Id = IssuedMailKey.Decode(wire) };
            if (PostgresRootAdmission.IsOperatorOccurrence(key) && (db?.UsesRootOperatorProtocol != true || bindings is null))
                throw new StoreException(Failure.Definite, "PostgreSQL operator inputs require the qualified operator owner.");
            if (bindings is not null)
            {
                if (r.Target is null) throw RootShape();
                var root = bindings.ForActor(r.Target);
                if (!bindings.Includes(root.Partition) || new InstanceRef(r.Target).Partition != root.Partition) throw RootShape();
                var entity = new MessageEntity { Id = r.Id!, InboxScope = key.Scope, Target = r.Target, Kind = r.Kind!,
                    JobGeneration = r.JobGeneration!.Value, Start = r.Start, Payload = r.Payload, Sender = r.Sender, Due = r.Due!.Value, ReplyTo = r.ReplyTo, KeepUntil = r.KeepUntil };
                var message = key.Scope == 0 ? (db?.UsesSqliteRootRuntime == true ? DecodeSqliteCreator(entity, db.UsesRootChildren) : PostgresRootAdmission.DecodeCreator(entity, db?.UsesRootChildren == true))
                    with { FoundationRootBinding = (root.Actor, root.Tenant, root.Reference) }
                    : DecodeRootInput(db!, entity, root.Reference, RootSelfIssuer, RootJobsEnabled, RootTimedJobSettlementEnabled);
                if (root != bindings.ForInput(message.InboxKey)) throw RootShape();
                return new Stored(message, r.Seq!.Value, r.Seen!.Value, r.Attempts!.Value, r.Trial!.Value)
                {
                    RootCreator = key.Scope == 0 && db?.UsesRootParkOpening == true &&
                        r is GeneratedPollRow { BirthTableOid: > 0 and var birthTableOid, Seq: > 0 and var creatorSeq }
                        ? new PostgresCreatorWitness(_creatorWitnessIssuer, root, message, birthTableOid, creatorSeq) : null,
                    // A held start's caller is the root's tenant's, as a held direct input's is.
                    ReplyTenant = message.ReplyTo is not null ? root.Tenant : null
                };
            }
            if (key.Match is null &&
                (PostgresRootAdmission.IsStoredCreator(r.Start) || PostgresRootAdmission.IsStoredDirect(r.Start) ||
                    PostgresRootAdmission.IsStoredOperator(r.Start) || IsStoredRootChildNotice(r.Start) || IsStoredRootChildInput(r.Start) || r.Start == RootChildCascadeWire || key.Scope is RootSelfScope or RootJobScope or RootTimedJobScope))
                throw new StoreException(Failure.Definite, "PostgreSQL public inputs require a qualified foundation owner.");
            return new Stored(new Message(key.Id, new InstanceRef(r.Target!), r.Kind!, r.Payload, r.Sender, r.Start is null ? null : Json.Read<StartSpec>(r.Start), r.Due == 0 ? null : r.Due, r.KeepUntil, r.ReplyTo) { JobGeneration = r.JobGeneration!.Value }.WithInboxScope(key.Scope, key.Match),
                r.Seq!.Value, r.Seen!.Value, r.Attempts!.Value, r.Trial!.Value);
        }).ToList();
        return new Polled(messages, rows[0].Now);
    }

    public ValueTask<bool> AddAsync(Message message, CancellationToken cancellationToken = default)
    {
        Kinds.RequireApplicationSend(message.Kind);
        return InsertAsync(message.AsOrdinary(), cancellationToken);
    }

    public async ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default)
    {
        CreationProtocol.RejectUnsupported(delivery.Message);
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        return await EventInsert.Run(db, Engine, postgres, ToEntity(delivery.Message, 0, 0), cancellationToken);
    }

    private async ValueTask<bool> InsertAsync(Message message, CancellationToken cancellationToken)
    {
        CreationProtocol.RejectUnsupported(message);
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        var m = ToEntity(message, 0, 0);
        if (Engine is not null) return await Engine.AddAsync(db, m, cancellationToken);
        var seq = postgres ? ("", "") : (""", "Seq" """, """, (SELECT COALESCE(MAX("Seq"), 0) + 1 FROM "Messages")""");
        return await db.Database.ExecuteSqlRawAsync(
            $$"""
              INSERT INTO "Messages" ("InboxScope", "Id", "Partition", "Target", "Kind", "Payload", "Sender", "Start", "Due", "Seen", "Attempts", "Trial", "KeepUntil", "Done", "ReplyTo"{{seq.Item1}})
              VALUES ({10}, {0}, {1}, {2}, {3}, CAST({4} AS TEXT), CAST({5} AS TEXT), CAST({6} AS TEXT), {7}, 0, 0, 0, CAST({8} AS BIGINT), {{False}}, CAST({9} AS TEXT){{seq.Item2}})
              ON CONFLICT ("Id", "InboxScope") DO NOTHING
              """,
            [m.Id, m.Partition, m.Target, m.Kind, m.Payload!, m.Sender!, m.Start!, m.Due, m.KeepUntil!, m.ReplyTo!, m.InboxScope], cancellationToken) == 1;
    }

    public async ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        if (db.UsesSqliteRootRuntime && _ordinaryRoots is { Discover: true } sqliteRoots)
            return await LoadSqliteWorkerRootsAsync(db, sqliteRoots, ids, cancellationToken);
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        if (_ordinaryRoots is { } root)
        {
            if (postgres && root.Discover && db.RequiresPinnedRootNamespace)
                return await LoadPostgresWorkerRootsAsync(db, root, ids, cancellationToken);
            root = await ResolveWorkerRootsAsync(root, ids, [], cancellationToken);
            var found = new List<InstanceRow>();
            foreach (var binding in ids.Distinct().Select(root.ForActor))
                if (await ReadFirstRootAsync(binding.Tenant, binding.Reference, cancellationToken) is { } image)
                    found.Add(WorkerRow(binding, image));
            return found;
        }
        var rows = await db.Instances.AsNoTracking().Where(i => ids.Contains(i.Id)).ToListAsync(cancellationToken);
        return rows.Select(Snapshot).ToList();
    }

    private static InstanceRow Snapshot(InstanceEntity i)
    {
        return StoredState.Restore(new(i.Id,i.Model,i.Definition,i.Status,i.State,i.Revision,i.Parent,i.Fault,i.Jobs,i.History,
            i.Suspended,i.Children,i.StateVersion,Retired:i.Retired,CustomHandles:i.CustomHandles) { NextJobGeneration = i.NextJobGeneration });
    }

    private sealed class RequestedActor
    {
        public int Ordinal { get; set; }
        public int FirstEquivalent { get; set; }
        public string Name { get; set; } = "";
    }

    public bool HasActorAliases => Engine is MySqlEngine or SqlServerEngine;

    public async ValueTask<IReadOnlyList<ActorLookup>> LoadActorsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        if (!HasActorAliases) return ActorLookup.Ordinal(ids, await LoadAsync(ids, cancellationToken));
        var names = ids.ToArray();
        if (names.Length == 1)
        {
            var row = (await LoadAsync(names, cancellationToken)).SingleOrDefault();
            return [new(names[0], row?.Id ?? names[0], row)];
        }
        // CS/CI, accent and padding equality come from the same database that owns Instances.Id.
        // Ordinals identify exact input spellings without asking the CLR to reproduce the database collation.
        const string select = "SELECT input.Ordinal, input.Name, MIN(input.Ordinal) OVER(PARTITION BY input.Name) AS FirstEquivalent FROM (";
        var sql = Engine is MySqlEngine
            ? select + "SELECT CAST(j.n-1 AS SIGNED) AS Ordinal, j.name AS Name FROM JSON_TABLE({0}, '$[*]' COLUMNS(n FOR ORDINALITY, name LONGTEXT PATH '$')) j) input"
            : select + "SELECT CAST(j.[key] AS int) AS Ordinal, j.value COLLATE DATABASE_DEFAULT AS Name FROM OPENJSON({0}) j) input";
        await using var db = create();
        var requested = db.Database.SqlQueryRaw<RequestedActor>(sql, Json.Write(names));
        var matches = await (from r in requested join i in db.Instances.AsNoTracking() on r.Name equals i.Id into rows
            from row in rows.DefaultIfEmpty() select new { r.Ordinal, r.FirstEquivalent, Row = row }).ToListAsync(cancellationToken);
        return matches.Select(m => new ActorLookup(names[m.Ordinal], m.Row?.Id ?? names[m.FirstEquivalent], m.Row is null ? null : Snapshot(m.Row))).ToList();
    }

    public async ValueTask PublishAsync(EventRow @event, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        if (Engine is not null) { await Engine.PublishAsync(db, @event, cancellationToken); return; }
        await db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "Events" ("Key", "Id", "Payload", "KeepUntil") VALUES ({0}, {1}, CAST({2} AS TEXT), {3}) ON CONFLICT DO NOTHING""",
            [@event.Key, @event.Id, @event.Payload!, @event.KeepUntil], cancellationToken);
    }

    public async ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        var rows = await db.Subscriptions.AsNoTracking().Where(s => s.Key == key).ToListAsync(cancellationToken);
        return rows.Select(s => new SubscriptionRow(s.Key, s.Instance, s.Wait, s.Start is null ? null : Json.Read<StartSpec>(s.Start))).ToList();
    }

    public async ValueTask SubscribeAsync(SubscriptionRow subscription, CancellationToken cancellationToken = default)
    {
        CreationProtocol.RejectUnsupported(subscription);
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        if (Engine is not null) { await Engine.SubscribeAsync(db, subscription, cancellationToken); return; }
        await db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "Subscriptions" ("Key", "Instance", "Wait", "Partition", "Start") VALUES ({0}, {1}, {2}, 0, CAST({3} AS TEXT)) ON CONFLICT DO NOTHING""",
            [subscription.Key, subscription.Instance, subscription.Wait, Json.Write(subscription.Start)], cancellationToken);
    }

    public async ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        var rows = await (from e in db.Events.AsNoTracking()
            join s in db.Subscriptions.AsNoTracking() on e.Key equals s.Key
            where e.Key == published.Key && e.Id == published.Id
            orderby s.Instance, s.Wait
            select new { Event = e, Wait = s }).ToListAsync(cancellationToken);
        return rows.Select(x => Match(x.Event, x.Wait)).ToList();
    }

    public async ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken cancellationToken = default)
    {
        // This provider has no qualified subscription rows. A stale qualified meet cannot select a legacy registration.
        var unqualified = waits.Where(w => !CreationProtocol.Qualified(w)).ToArray();
        if (unqualified.Length == 0) return [];
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        // One parameter carries the whole ticket, avoiding per-wait SQL parameters and expression-depth limits.
        var unpack = Engine switch
        {
            SqlServerEngine => """SELECT w."Key",w."Instance",w."Wait" FROM OPENJSON({0}) WITH ("Key" nvarchar(max), "Instance" nvarchar(max), "Wait" nvarchar(max)) w""",
            MySqlEngine => """SELECT w."Key",w."Instance",w."Wait" FROM JSON_TABLE({0}, '$[*]' COLUMNS ("Key" TEXT PATH '$.Key',"Instance" TEXT PATH '$.Instance',"Wait" TEXT PATH '$.Wait')) w""",
            _ when postgres => """SELECT * FROM jsonb_to_recordset({0}::jsonb) AS w("Key" text,"Instance" text,"Wait" text)""",
            _ => """SELECT value->>'$.Key' AS "Key",value->>'$.Instance' AS "Instance",value->>'$.Wait' AS "Wait" FROM json_each({0})""",
        };
        var selectedSql = Q($"""
            SELECT s.* FROM "Subscriptions" s WHERE EXISTS (SELECT 1 FROM ({unpack}) w
            WHERE s."Key"=w."Key" AND s."Instance"=w."Instance" AND s."Wait"=w."Wait")
            """);
        var selected = db.Subscriptions.FromSqlRaw(selectedSql, Json.Write(unqualified.Select(w => new { w.Key, w.Instance, w.Wait }))).AsNoTracking();
        var kept = db.Events.FromSqlRaw(Q($"""SELECT * FROM "Events" WHERE "KeepUntil" >= {Now}""")).AsNoTracking();
        var rows = await (from e in kept join s in selected on e.Key equals s.Key
            orderby e.Id, s.Instance, s.Wait select new { Event = e, Wait = s }).ToListAsync(cancellationToken);
        return rows.Select(x => Match(x.Event, x.Wait)).ToList();
    }

    private static EventRoute Match(EventEntity e, SubscriptionEntity s) =>
        EventRoute.FromLegacyStoreJoin(new(e.Key, e.Id, e.Payload, e.KeepUntil), new(s.Key, s.Instance, s.Wait, s.Start is null ? null : Json.Read<StartSpec>(s.Start)));

    public async ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        var rows = await db.Events.FromSqlRaw(Q($"""SELECT * FROM "Events" WHERE "KeepUntil" >= {Now}""")).AsNoTracking().Where(e => keys.Contains(e.Key)).ToListAsync(cancellationToken);
        return rows.Select(e => new EventRow(e.Key, e.Id, e.Payload, e.KeepUntil)).ToList();
    }

    public async ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireStoreVersionsAsync(db, cancellationToken);
        var rows = await db.Journal.AsNoTracking().Where(j => j.Partition == partition && j.Position > after).OrderBy(j => j.Position).Take(take).ToListAsync(cancellationToken);
        return rows.Select(j => new JournalRow(j.Partition, j.Position, j.Instance, j.Revision, j.Entries)).ToList();
    }

    public async ValueTask<IReadOnlyList<JournalRow>> ReadJournalOfAsync(int partition, string instance, long after, CancellationToken cancellationToken = default)
    {
        await using var db = create();      // the index on Journal(Partition, Instance)
        await RequireStoreVersionsAsync(db, cancellationToken);
        // With RCSI disabled a SQL Server scan needs range locks to hold its committed image for this statement.
        var journal = Engine is SqlServerEngine { ReadCommittedSnapshot: false }
            ? db.Journal.FromSqlRaw("SELECT * FROM [Journal] WITH (HOLDLOCK)")
            : db.Journal.AsQueryable();
        var rows = await journal.AsNoTracking().Where(j => j.Partition == partition && j.Instance == instance && j.Position > after).OrderBy(j => j.Position).ToListAsync(cancellationToken);
        return rows.Select(j => new JournalRow(j.Partition, j.Position, j.Instance, j.Revision, j.Entries)).ToList();
    }

    private sealed class ProjectionRow
    {
        public long Position { get; set; }
        public long Written { get; set; }
    }

    public async ValueTask<Projection> ProjectedAsync(int partition, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireStoreVersionsAsync(db, cancellationToken);
        var rows = await db.Database.SqlQueryRaw<ProjectionRow>(
            Q("""SELECT (SELECT "Position" FROM "Projections" WHERE "Partition" = {0}) AS "Position", (SELECT "Position" FROM "Partitions" WHERE "Id" = {0}) AS "Written" """),
            partition).ToListAsync(cancellationToken);
        return new Projection(rows[0].Position, rows[0].Written);
    }

    public async ValueTask<bool> ProjectAsync(int partition, long from, long to, IReadOnlyList<JournalRow> rows, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireStoreVersionsAsync(db, cancellationToken);
        var changes = ViewChange.From(rows);
        var deleted = changes.Where(v => v.Commits == 0).Select(v => v.Instance).ToArray();
        var views = changes.Where(v => v.Commits > 0).ToList();
        if (postgres && Engine is null)
        {
            // After the format check, PostgreSQL writes the view and cursor in one statement.
            // The view rows change only if the cursor still matches the round's starting position.
            var moved = await db.Database.SqlQueryRaw<int>(
                """
                WITH moved AS (UPDATE "Projections" SET "Position" = {0} WHERE "Partition" = {1} AND "Position" = {2} RETURNING 1),
                up AS (INSERT INTO "Views" ("Instance", "Partition", "Revision", "Commits")
                       SELECT v.i, {1}, v.r, v.c FROM unnest({3}::text[], {4}::bigint[], {5}::integer[]) AS v(i, r, c) WHERE EXISTS (SELECT 1 FROM moved)
                       ON CONFLICT ("Instance") DO UPDATE SET "Revision" = excluded."Revision", "Commits" = CASE WHEN excluded."Instance" = ANY({7}::text[]) THEN excluded."Commits" ELSE "Views"."Commits" + excluded."Commits" END),
                gone AS (DELETE FROM "Views" WHERE "Instance" = ANY({6}::text[]) AND EXISTS (SELECT 1 FROM moved))
                SELECT COUNT(*)::int AS "Value" FROM moved
                """,
                to, partition, from, views.Select(v => v.Instance).ToArray(), views.Select(v => v.Revision).ToArray(), views.Select(v => v.Commits).ToArray(), deleted, views.Where(v => v.Reset).Select(v => v.Instance).ToArray())
                .ToListAsync(cancellationToken);
            return moved[0] == 1;
        }
        await using var transaction = await (Engine?.BeginAsync(db, cancellationToken) ?? db.Database.BeginTransactionAsync(cancellationToken));
        var movedRows = await db.Database.ExecuteSqlRawAsync(Q("""UPDATE "Projections" SET "Position" = {0} WHERE "Partition" = {1} AND "Position" = {2}"""), [to, partition, from], cancellationToken);
        if (movedRows != 1) return false;
        if (Engine is not null)
        {
            await Engine.ProjectViewsAsync(db, partition, rows, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        foreach (var group in views.GroupBy(v => v.Reset))
        {
            string commits = group.Key ? "excluded.\"Commits\"" : "\"Views\".\"Commits\" + excluded.\"Commits\"";
            foreach (var chunk in group.Chunk(200))     // SQLite: 4 parameters per row
                await db.Database.ExecuteSqlRawAsync(
                    $$"""INSERT INTO "Views" ("Instance", "Partition", "Revision", "Commits") VALUES {{string.Join(", ", chunk.Select((_, i) => $"({{{4 * i}}}, {{{4 * i + 1}}}, {{{4 * i + 2}}}, {{{4 * i + 3}}})"))}} ON CONFLICT ("Instance") DO UPDATE SET "Revision" = excluded."Revision", "Commits" = {{commits}} """,
                    chunk.SelectMany(v => new object[] { v.Instance, partition, v.Revision, v.Commits }), cancellationToken);
        }
        foreach (var chunk in deleted.Chunk(500))
            await db.Database.ExecuteSqlRawAsync(Q($"""DELETE FROM "Views" WHERE "Instance" IN ({string.Join(", ", chunk.Select((_, i) => $"{{{i}}}"))})"""), chunk, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async ValueTask<IReadOnlyList<ViewRow>> ReadViewsAsync(IReadOnlyCollection<string> instances, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await RequireStoreVersionsAsync(db, cancellationToken);
        var rows = await db.Views.AsNoTracking().Where(v => instances.Contains(v.Instance)).ToListAsync(cancellationToken);
        return rows.Select(v => new ViewRow(v.Instance, v.Revision, v.Commits)).ToList();
    }

    public async ValueTask<int> SweepAsync(CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = db.UsesRootParkOpening ? await BeginPinnedRootOperationAsync(db, cancellationToken) : null;
        if (pinned is null) await RequireStoreVersionsAsync(db, cancellationToken);
        var keep = db.UsesRootParkOpening ? """ AND "FoundationKeptBy" IS NULL""" : "";
        var removed = await db.Database.ExecuteSqlRawAsync(Q($"""DELETE FROM "Messages" WHERE "Done" <> {False} AND "KeepUntil" < {Now}{keep}; DELETE FROM "Events" WHERE "KeepUntil" < {Now}"""), cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
        return removed;
    }

    private MessageEntity MailKey(InboxKey key, long seen = 0, long trial = 0)
    {
        if (Engine is null) key = IssuedMailKey.ToTextKey(key);
        var exact = Engine is SqlServerEngine or MySqlEngine && key.HasIssuedOrigin;
        return new() { Id = exact ? "" : key.Id, IssuedWire = exact ? IssuedMailKey.Encode(key.Id) : [],
            InboxScope = key.Scope, EventMatch = EventInsert.Bytes(key.Match), Seen = seen, Trial = trial };
    }

    private MessageEntity ToEntity(Message m, long seen, long seq)
    {
        var entity = MailKey(m.InboxKey, seen);
        entity.Seq = seq;
        entity.Partition = m.Target.Partition;
        entity.Target = m.Target.Id;
        entity.Kind = m.Kind;
        entity.Payload = m.Payload;
        entity.JobGeneration = m.JobGeneration;
        entity.Sender = m.Sender;
        entity.Start = m.Start is null ? null : Json.Write(m.Start);
        entity.Due = m.Due ?? 0;
        entity.KeepUntil = m.KeepUntil;
        entity.ReplyTo = m.ReplyTo;
        return entity;
    }

    /// <summary>What a failure means: it did not happen and may be retried, it did not happen and never will, or nobody knows.</summary>
    private StoreException Classify(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is StoreException classified) return classified;
            if (Engine?.Classify(inner) is { } failure) return new StoreException(failure, inner.Message, e);
            if (inner is PostgresException pg)
                return new StoreException(pg.SqlState is "40001" or "40P01" or "55P03" ? Failure.Transient : pg.SqlState == "KJG01" || pg.SqlState.StartsWith("22") || pg.SqlState.StartsWith("23") ? Failure.Definite : Failure.Unknown, pg.MessageText, e);
            if (inner is SqliteException lite)
                return new StoreException(lite.SqliteErrorCode is 5 or 6 ? Failure.Transient : lite.SqliteErrorCode == 19 ? Failure.Definite : Failure.Unknown, lite.Message, e);     // BUSY is retry, not reset
        }
        return new StoreException(Failure.Unknown, e.Message, e);
    }
}
