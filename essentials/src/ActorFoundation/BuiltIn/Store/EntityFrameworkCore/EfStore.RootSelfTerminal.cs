using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static readonly string UnkeptRootSelf = $"""
        "InboxScope" = {RootSelfScope} AND "EventMatch" IS NULL AND "FoundationKeptBy" IS NULL
        """;

    private static string TerminalRootSelfIndex(KernelDb db) =>
        $"""("Partition", "Target", "Id" COLLATE {TerminalRootSelfCollation(db)}) WHERE {UnkeptRootSelf}""";

    private static string TerminalRootSelfCollation(KernelDb db) => RootDefinitionStatements.For(db).TerminalSelfCollation;

    // End removes this creation's timers. Retirement also removes its immediate private sends. Kept rows stay with the Park.
    // Read small pages of the signed headers, without transferring any private content, in the locked terminal checkpoint.
    internal static async Task<bool> ClearTerminalRootSelfAsync(KernelDb db, CreationAddress actor, int partition, long revision,
        FoundationSelfIssuer? issuer, bool includeImmediate, CancellationToken token)
    {
        if (!db.UsesRootPrivateParkInputs) return true;
        if (actor.Creation != 1) return false;
        const int pageSize = 64;
        var statements = RootSelfStatements.For(db);
        var origin = CreationProtocol.Origin(actor.Id, actor.Creation);

        var cursor = origin + "#";
        while (true)
        {
            var page = await statements.ReadTerminalSelfAsync(db, actor.Id, partition, cursor, origin + "$", includeImmediate, pageSize,
                token);
            if (page.Count == 0) return true;
            if (issuer is not { DistinguishesTimers: true }) return false;
            var exact = new List<string>(page.Count);
            foreach (var candidate in page)
            {
                try
                {
                    var body = ReadRootSelfHeader(candidate.Header);
                    if (body.Revision > revision) continue;
                    AuthenticateRootSelfId(issuer, actor.Id, candidate.Id, candidate.Kind, candidate.Due, body);
                    exact.Add(candidate.Id);
                }
                catch (Exception error) when (error is NotSupportedException or FormatException or System.Text.Json.JsonException)
                {
                    // An unrecognized row is not this writer's to delete. Retirement will still check the remaining residue.
                }
            }

            if (exact.Count > 0)
            {
                var count = await statements.DeleteSelfAsync(db, actor.Id, partition, exact, token);
                if (count != exact.Count) return false;
            }
            if (page.Count < pageSize) return true;
            cursor = page[^1].Id;
        }
    }
}
