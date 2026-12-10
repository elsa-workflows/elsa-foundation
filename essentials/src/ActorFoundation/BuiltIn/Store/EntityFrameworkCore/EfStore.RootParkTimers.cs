namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // The timer wire lets the quote seek only live or Park-retained timers, including a timer with a zero due time.
    internal static readonly string ParkTimerRowPredicate = $"""
        "InboxScope" = {RootSelfScope} AND "EventMatch" IS NULL AND "Kind" = '{RootSelfTimerWire}'
            AND (NOT "Done" OR "FoundationKeptBy" IS NOT NULL)
        """;

    private static readonly string ParkTimerIndex = $"""("Partition", "Target", "Id") WHERE {ParkTimerRowPredicate}""";

    internal static async Task<string?> ReadRootParkTimersAsync(KernelDb db, string actor, int partition,
        FoundationSelfIssuer? issuer, bool lockRows, CancellationToken token)
    {
        if (!db.UsesRootPrivateParkInputs || issuer is null) return null;
        var rows = await RootSelfStatements.For(db).ReadParkTimersAsync(db, actor, partition, lockRows, token);
        if (!rows[0].Fits) return null;
        return DurableKeyJson.Write(rows.Where(row => row.Id is not null).Select(row =>
        {
            var timer = DecodeRootSelf(new MessageEntity
            {
                Id = row.Id!, InboxScope = RootSelfScope, Target = actor, Kind = row.Kind!,
                Sender = row.Sender, Payload = row.Payload, Start = row.Start, Due = row.Due!.Value, KeepUntil = row.KeepUntil,
                ReplyTo = row.ReplyTo, JobGeneration = row.JobGeneration!.Value
            }, issuer);
            return new FoundationRootParkTimer(timer.Id, row.Seq!.Value, (ParkKeepReason?)row.KeptBy, row.Bytes!.Value,
                FoundationRootParkTimer.Digest(timer));
        }).ToArray());
    }
}
