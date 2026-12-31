using Elsa.Actors.Admissions;
using Elsa.Actors.Nodes;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public static class AdmissionProbe
{
    public const int MaxPartitions = FoundationRootCreator.MaxPartitions;
    public const int MaxLabels = HeaderLimits.MaxLabels;
    public const string HeldDirectPrefix = RootAdmissionWire.HeldDirectPrefix;
    public static bool Owns(RuntimeNode node, int partition) => node.Runtime.Owns(partition);
    public static Message DecodeCreator(MessageEntity row) => CreatorRows.Decode(row);
    public static Message DecodeDirect(ActorDb db, MessageEntity row, string reference) => DirectRows.Decode(db, row, reference);

    public static async Task<string> IssuerAsync(DbContext engine, CancellationToken token) =>
        await StoreIssuer.FindAsync(engine, token) is { } issuer ? Convert.ToHexString(issuer.Key) : "none";

    public static async Task<long[]> PollAsync(Func<ActorDb> open, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(open, token);
        return [.. (await new InboxPoll(snapshot, snapshot.Now, limit).ReadAsync([0], token)).Select(read => read.Message.Seq)];
    }
}

public sealed class ReplyFrames(byte[] key)
{
    private readonly PostgresReplyFrames _frames = new(key);
    public string Channel(string node) => _frames.Channel(node);
    public string[] Encode(string channel, Reply reply) => _frames.Encode(channel, reply);
}
