using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads the inbox rows of first messages back, which create workflows.</summary>
internal static class CreatorRows
{
    internal static bool IsCreator(string? start) => start?.StartsWith(CreatorPrefix, StringComparison.Ordinal) == true;

    /// <summary>The first message of a workflow that has not taken its first turn, or null.</summary>
    internal static async Task<Message?> ReadPendingAsync(EngineDbContext engine, string tenant, string reference, CancellationToken token)
    {
        var row = await (
            from birth in engine.Set<RootBirthEntity>()
            join message in engine.Set<StoredMessage>() on birth.Creator equals message.Id
            where birth.Tenant == tenant && birth.Reference == reference && message.InboxScope == 0 && message.Target == birth.Actor && !message.Done
            select message).AsNoTracking().SingleOrDefaultAsync(token);
        return row is null ? null : Decode(WorkflowInbox.ToEngine(row));
    }

    internal static PendingRootStartHeader Header(string reference, string? start)
    {
        if (!IsCreator(start)) throw new StoreException(Failure.Definite, "Invalid generated root creator.");
        var spec = ReadCreator(start!).Spec;
        return new(reference, spec.Model, spec.Definition);
    }

    private static StoredRoot ReadCreator(string start) => DurableKeyJson.Read<StoredRoot>(start[CreatorPrefix.Length..]);

    internal static Message Decode(MessageEntity row)
    {
        if (row.JobGeneration != 0 || !IsCreator(row.Start) || row.Kind != Kinds.Start || row.Id != "root:" + row.Target)
            throw new StoreException(Failure.Definite, "Invalid generated root creator.");
        if (row.ReplyTo is not null && (row.Due != 0 || ReplyTo.Parse(row.ReplyTo) is not { Node.Length: > 0, Request.Length: > 0, Deadline: > 0 }))
            throw new StoreException(Failure.Definite, "Invalid reply route of a generated root creator.");
        var stored = ReadCreator(row.Start!);
        var digest = FoundationRootCreator.OperationDigest(stored.Id);
        var child = row.Sender is not null;
        var validIdentity = child
            ? new InstanceRef(row.Target).ChildAddress && CreationProtocol.IsPhysicalAddress(row.Target) && stored.Spec.Creation?.Intent ==
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Target))) &&
                (stored.Spec.Parent == row.Sender && stored.Spec.ParentCreation == 1 || stored.Spec.Parent is null && stored.Spec.ParentCreation == 0) &&
                row.ReplyTo is null && row.Due == 0 && !stored.ExplicitZeroDue
            : stored.Spec.Parent is null && stored.Spec.ParentCreation == 0 && stored.Spec.Creation?.Intent == digest;
        if (stored.Spec is not { Creation: { Generation: 1, Previous: 0 } } || !validIdentity ||
            (stored.EscapedInput ? row.Payload is not null : stored.Spec.Input is not null))
            throw new StoreException(Failure.Definite, "Invalid generated root creation or input.");
        var spec = stored.Spec with { Input = stored.EscapedInput ? stored.Spec.Input : row.Payload };
        return child
            ? new Message(stored.Id, new(row.Target), Kinds.Start, spec.Input, row.Sender, spec, TargetCreation: 1, SenderCreation: 1)
                { BindFoundationChild = true, StorageId = row.Id }
            : FoundationRootCreator.Create(new(row.Target), stored.Id, digest, spec, row.Due != 0 || stored.ExplicitZeroDue ? row.Due : null, row.ReplyTo);
    }
}
