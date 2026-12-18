using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal static Task LockEventStartTablesAsync(KernelDb db, CancellationToken token)
    {
        const string tables = """
            LOCK TABLE ONLY "FoundationEventStartSlots", ONLY "FoundationEventStartRegistrations", ONLY "FoundationEventStartTargets"
            """;
        var staged = db.UsesRootPagedPublicEvents ? """, ONLY "FoundationPagedEventStarts" """ : "";
        return db.Database.ExecuteSqlRawAsync(tables + staged + " IN ACCESS SHARE MODE", token);
    }

    internal static FormattableString BindEventStarts(KernelDb db, FormattableString sql, PinnedRootSource pin)
    {
        const string tables = """
            ('"FoundationEventStartSlots"'), ('"FoundationEventStartRegistrations"'), ('"FoundationEventStartTargets"'), ('"FoundationRootBirths"')
            """;
        var staged = db.UsesRootPagedPublicEvents ? """ , ('"FoundationPagedEventStarts"') """ : "";
        return WithAdmissionSource(sql, pin, RootEventStarts.Source, db.UsesRootPagedPublicEvents ? 5 : 4,
            tables + staged, requirePermanentDirectRelations: true);
    }

    internal static Task LockPublicEventStartTablesAsync(KernelDb db, CancellationToken token)
    {
        const string tables = """
            LOCK TABLE ONLY "FoundationPublicEventStarts", ONLY "FoundationPublicEventTargets", ONLY "FoundationPublicEventPublications",
                ONLY "FoundationPublicEventHorizons", ONLY "FoundationPublicEventLiveWaits", ONLY "FoundationPublicEventLiveReceipts",
                ONLY "FoundationRootIssuer", ONLY "FoundationRootBirths", ONLY "Instances", ONLY "Subscriptions", ONLY "Messages"
            """;
        var host = db.UsesRootPublicEventHost ? """, ONLY "FoundationPublicEventHost" """ : "";
        var dispatch = db.UsesRootPagedPublicEvents ? """, ONLY "FoundationPublicEventDispatch", ONLY "FoundationPagedEventStarts" """ : "";
        var bridge = db.UsesAuthoredStandaloneEvents
            ? """, ONLY "FoundationAuthoredStandaloneEventHost", ONLY "FoundationAuthoredStandaloneEventTransfers" """ : "";
        var suppression = db.UsesFailedDeliveryRecovery ? """, ONLY "FoundationParkSkippedEvents" """ : "";
        return db.Database.ExecuteSqlRawAsync(tables + host + dispatch + bridge + suppression + " IN ACCESS SHARE MODE", token);
    }

    internal static FormattableString BindPublicEventStarts(KernelDb db, FormattableString sql, PinnedRootSource pin)
    {
        const string tables = """
            ('"FoundationPublicEventStarts"'), ('"FoundationPublicEventTargets"'), ('"FoundationPublicEventPublications"'), ('"FoundationPublicEventHorizons"'),
            ('"FoundationPublicEventLiveWaits"'), ('"FoundationPublicEventLiveReceipts"'), ('"FoundationRootIssuer"'), ('"FoundationRootBirths"'),
            ('"Instances"'), ('"Subscriptions"'), ('"Messages"')
            """;
        var host = db.UsesRootPublicEventHost ? """ , ('"FoundationPublicEventHost"') """ : "";
        var dispatch = db.UsesRootPagedPublicEvents ? """ , ('"FoundationPublicEventDispatch"'), ('"FoundationPagedEventStarts"') """ : "";
        var bridge = db.UsesAuthoredStandaloneEvents
            ? """ , ('"FoundationAuthoredStandaloneEventHost"'), ('"FoundationAuthoredStandaloneEventTransfers"') """ : "";
        var suppression = db.UsesFailedDeliveryRecovery ? """ , ('"FoundationParkSkippedEvents"') """ : "";
        return WithAdmissionSource(sql, pin, RootPublicEventStarts.Source,
            11 + (db.UsesRootPublicEventHost ? 1 : 0) + (db.UsesRootPagedPublicEvents ? 2 : 0) +
            (db.UsesAuthoredStandaloneEvents ? 2 : 0) + (db.UsesFailedDeliveryRecovery ? 1 : 0),
            tables + host + dispatch + bridge + suppression, requirePermanentDirectRelations: true);
    }

    internal static FormattableString WithEventSource(FormattableString sql, PinnedRootSource? pin) =>
        WithAdmissionSource(sql, pin, "/*event-source*/", 5,
            """('"Events"'), ('"Subscriptions"'), ('"FoundationRootBirths"'), ('"Instances"'), ('"Messages"')""");

    internal static FormattableString WithKeyedSource(FormattableString sql, PinnedRootSource? pin) =>
        WithAdmissionSource(sql, pin, RootKeyedAdmission.Source, 6,
            """
            ('"FoundationKeyBindings"'), ('"FoundationKeyReceipts"'), ('"FoundationRootBirths"'),
            ('"Messages"'), ('"Instances"'), ('"FoundationRootChildCascades"')
            """,
            requirePermanentDirectRelations: true);

    internal override Task LockEventStartSourcesAsync(KernelDb db, CancellationToken token) => LockEventStartTablesAsync(db, token);

    internal override Task LockPublicEventStartSourcesAsync(KernelDb db, CancellationToken token) =>
        LockPublicEventStartTablesAsync(db, token);

    internal override FormattableString BindEventStartSource(KernelDb db, FormattableString sql, RootSource pin) =>
        BindEventStarts(db, sql, Pin(pin)!);

    internal override FormattableString BindPublicEventStartSource(KernelDb db, FormattableString sql, RootSource pin) =>
        BindPublicEventStarts(db, sql, Pin(pin)!);

    internal override FormattableString BindEventSource(FormattableString sql, RootSource? pin) => WithEventSource(sql, Pin(pin));

    internal override FormattableString BindKeyedSource(FormattableString sql, RootSource pin) => WithKeyedSource(sql, Pin(pin));
}
