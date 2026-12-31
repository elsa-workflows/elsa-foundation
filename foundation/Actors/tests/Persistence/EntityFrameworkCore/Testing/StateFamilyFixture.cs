using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>The physical header, state bytes and job registrations of a prepared actor checkpoint.</summary>
public static class StateFamilyFixture
{
    public const string Prefix = Commits.RootState.Prefix;
    public static string? JobReference(InstanceRow row) => row.FoundationDispatchHeader?.Reference;
    public static int TerminalHeaderBytes(string model, string definition) => EfStore.RootTerminalHeaderBytes(model, definition);
    public static byte[] Encode(string state) => RootSelfContent.Encode(state);
    public static string Decode(byte[] wire) => RootSelfContent.Decode(wire);
    public static string? WriteJobs(params (string Key, long Generation)[] jobs) =>
        JobRegistry.Write([.. jobs.Select(job => new JobRegistration(job.Key, job.Generation))]);

    public static (string Key, long Generation)[] ReadJobs(string? jobs) =>
        [.. JobRegistry.Read(jobs).Select(job => (job.Key, job.Generation))];

    public static void CheckHeldReplies(IReadOnlyList<MessageEntity> rows, string reference, Message direct, string address, string route)
    {
        var command = OperatorRows.Decode(rows[1], reference);
        Check.That(direct is { Id: "approve", Payload: "\"Ada\"" } && direct.ReplyTo == address &&
            command is { Kind: Kinds.Terminate, Operator.RootHeldReply: true } && command.ReplyTo == route,
            $"the direct request decodes with its route and the operator decodes as a held Terminate");
        Check.That(DirectRows.Inspect(rows[0].Start, reference, rows[0].Id, rows[0].Kind, rows[0].Due, true).Id == "approve" &&
            OperatorRows.Inspect(rows[1].Start, reference, rows[1].Id, rows[1].Kind, rows[1].Due, true).Id == "stop",
            $"inspection reads both held headers");
    }
}
