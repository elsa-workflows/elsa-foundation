using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Saves what a workflow of <paramref name="tenant"/> sends to its children and to its parent, in the open transaction of <paramref name="db"/>.
/// Children live in the partition of their parent, so the owner of that partition is the only one who changes them, and nothing here needs a lock.
/// </summary>
internal sealed class ChildWriter(KernelDb db, ActorFoundationDbContext engine, string tenant)
{
    private readonly List<StoredMessage> _messages = [];

    /// <summary>False when the host has not protected the workflows that the children run. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, ActorFoundationDbContext engine, string tenant, RootChildEffects? effects,
        CancellationToken token)
    {
        if (effects is null) return true;
        if (effects.AwaitsProtection) return false;
        var writer = new ChildWriter(db, engine, tenant);
        if (effects.Starts.Length > 0) await writer.StartAsync(effects.ParentReference, effects.Starts, token);
        if (effects.JobPage is { } page) await writer.EndJobsAsync(page.Parent, page.Jobs, token);
        await writer.SendAsync(effects.Inputs, token);
        if (effects.Cascade is { } cascade) writer.BeginCascade(cascade);
        if (effects.Notice is { } notice) await writer.NotifyParentAsync(notice, token);
        await writer.SaveAsync(token);
        return true;
    }

    /// <summary>
    /// Ends the next page of jobs and children of a workflow that ended, when <paramref name="received"/> holds its reminder to do that.
    /// False when the reminder does not match what is left. The caller then rolls back.
    /// </summary>
    internal static async Task<bool> TryContinueCascadeAsync(KernelDb db, ActorFoundationDbContext engine, TerminalRootInputs received,
        CancellationToken token)
    {
        var parent = received.Root;
        var reminders = received.Keys.Where(key => key.Scope == InboxKey.FoundationOccurrenceScope &&
            key.Id.StartsWith(ChildCascadePrefix(parent.Reference), StringComparison.Ordinal)).ToArray();
        if (reminders.Length == 0) return true;
        if (reminders is not [var reminder] || received is not { ChildReference: { } reference, ChildHandle: { } handle }) return false;
        var cascade = await engine.Set<ChildCascadeEntity>().FindAsync([parent.Reference], token);
        if (cascade is null || reminder.Id != ChildCascadeKey(parent.Reference, cascade.Revision, cascade.Cursor)) return false;
        var writer = new ChildWriter(db, engine, parent.Tenant);
        await writer.EndNextPageAsync(parent, cascade, reference, handle, token);
        await writer.SaveAsync(token);
        return true;
    }

    private async Task StartAsync(string parent, RootChildStart[] starts, CancellationToken token)
    {
        foreach (var (reference, creator) in starts)
        {
            var (header, payload) = RootAdmissionWire.EncodeCreator(creator);
            if (!RootAdmissionWire.FitsEnvelope(header, payload))
                throw new StoreException(Failure.Definite, "The child creator exceeds its storage budget.");
            engine.Add(new RootBirthEntity
            {
                Tenant = tenant, Reference = reference, Actor = creator.Target.Id, Partition = creator.Target.Partition, Creation = 1, FirstRevision = 1,
                Creator = creator.InboxKey.Id, Fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!
            });
            _messages.Add(new()
            {
                Id = creator.InboxKey.Id, Target = creator.Target.Id, Partition = creator.Target.Partition, Kind = Kinds.Start, Start = header,
                Payload = payload, Sender = creator.Sender
            });
        }
        // The children of a workflow that a schedule started belong to that schedule's run as well.
        if (await engine.Set<ScheduleLineageEntity>().Where(row => row.Tenant == tenant && row.Reference == parent)
                .Select(row => row.RootReference).SingleOrDefaultAsync(token) is { } scheduled)
            engine.AddRange(starts.Select(start => new ScheduleLineageEntity { Tenant = tenant, Reference = start.Reference, RootReference = scheduled }));
    }

    /// <summary>Sends messages to children. A child that ended does not get them any more, but one that has not taken its first turn does.</summary>
    private async Task SendAsync(Message[] inputs, CancellationToken token)
    {
        if (inputs.Length == 0) return;
        var parent = inputs[0].Sender;
        var targets = inputs.Select(input => input.Target.Id).Distinct().ToArray();
        var children = engine.Set<StoredActor>();
        var starts = engine.Set<StoredMessage>().Where(start => start.InboxScope == 0 && !start.Done && start.Sender == parent);
        var reachable = await engine.Set<RootBirthEntity>()
            .Where(birth => birth.Tenant == tenant && birth.Creation == 1 && targets.Contains(birth.Actor) &&
                (children.Any(child => child.Id == birth.Actor && child.Partition == birth.Partition && child.Parent == parent &&
                    child.TerminalRevision == null && !child.Retired) ||
                 starts.Any(start => start.Id == birth.Creator && start.Partition == birth.Partition && start.Target == birth.Actor)))
            .Select(birth => birth.Actor).ToHashSetAsync(token);
        // The children that this turn starts are not in the database yet.
        reachable.UnionWith(_messages.Select(start => start.Target));
        foreach (var input in inputs)
        {
            var header = EncodeChildInput(input);
            if (reachable.Contains(input.Target.Id)) Send(input, header);
        }
    }

    /// <summary>Tells the parent that this child ended. A parent that ended itself still counts the children that are left.</summary>
    private async Task NotifyParentAsync(Message notice, CancellationToken token)
    {
        var final = DurableKeyJson.Read<FoundationChildNotice>(notice.Payload!).Final;
        var header = EncodeChildNotice(notice, final);
        if (await engine.Set<StoredActor>().AnyAsync(parent => parent.Id == notice.Target.Id && parent.Partition == notice.Target.Partition &&
                parent.Tenant == tenant && !parent.Retired && (parent.TerminalRevision == null || final && parent.Children != null), token))
            Send(notice, header);
    }

    private void Send(Message message, string header) => _messages.Add(new()
    {
        Id = message.InboxKey.Id, InboxScope = InboxKey.FoundationOccurrenceScope, Target = message.Target.Id, Partition = message.Target.Partition,
        Kind = message.Kind, Start = header, Sender = message.Sender
    });

    private void BeginCascade(RootChildCascade cascade)
    {
        engine.Add(new ChildCascadeEntity
        {
            Reference = cascade.Parent.Reference, Revision = cascade.Revision, Cursor = cascade.Cursor, Children = Json.Write(cascade.Children),
            Jobs = cascade.Jobs is { } jobs ? Json.Write(jobs) : null
        });
        Remind(cascade.Parent, cascade.Revision, cascade.Cursor);
    }

    /// <summary>Lets the workflow continue at <paramref name="cursor"/> in its next transaction.</summary>
    private void Remind(WorkerRoot parent, long revision, int cursor) => _messages.Add(new()
    {
        Id = ChildCascadeKey(parent.Reference, revision, cursor), InboxScope = InboxKey.FoundationOccurrenceScope, Target = parent.Actor,
        Partition = parent.Partition, Kind = Kinds.Cascade, Start = RootChildCascadeWire, Sender = parent.Actor
    });

    private async Task EndNextPageAsync(WorkerRoot parent, ChildCascadeEntity cascade, Func<string, CreationAddress, string> reference,
        Func<string, string> handle, CancellationToken token)
    {
        var children = Json.Read<CreationAddress[]>(cascade.Children);
        var jobs = cascade.Jobs is null ? [] : Json.Read<RootCascadeJobs>(cascade.Jobs).Entries;
        var (first, total) = (cascade.Cursor, checked(jobs.Length + children.Length));
        var next = Math.Min(first + CascadeProtocol.PageLimit, total);
        if (first < jobs.Length) await EndJobsAsync(parent, jobs[first..Math.Min(next, jobs.Length)], token);
        var ends = new List<Message>();
        for (var ordinal = Math.Max(first, jobs.Length); ordinal < next; ordinal++)
        {
            var child = children[ordinal - jobs.Length];
            var id = handle(FormattableString.Invariant(
                $"cascade:{CreationProtocol.Origin(parent.Actor, 1)}#cascade-child:{cascade.Revision}:{ordinal}"));
            ends.Add(new(id, new(child.Id), Kinds.Terminate, Sender: parent.Actor, TargetCreation: 1, SenderCreation: 1)
                { StorageId = ChildOccurrence(reference(parent.Tenant, child), id) });
        }
        await SendAsync([.. ends], token);

        if (next == total) engine.Remove(cascade);
        else
        {
            cascade.Cursor = next;
            Remind(parent, cascade.Revision, next);
        }
    }

    /// <summary>Ends jobs of a workflow that ended. A job that ended before keeps its receipt.</summary>
    private async Task EndJobsAsync(WorkerRoot parent, JobRegistration[] jobs, CancellationToken token)
    {
        await new JobMessages(EngineDialect.For(db), engine, parent.Actor).DeleteAsync(jobs, token);
        var generations = Array.ConvertAll(jobs, job => job.Generation);
        await engine.Set<WorkerAssignmentEntity>()
            .Where(row => row.Tenant == parent.Tenant && row.Partition == parent.Partition && row.Actor == parent.Actor && row.Creation == 1 &&
                generations.Contains(row.Generation) && row.ReceiptUntil == null)
            .ExecuteDeleteAsync(token);
    }

    private async Task SaveAsync(CancellationToken token)
    {
        await EngineDialect.For(db).NumberAsync(engine, _messages, token);
        // EF writes the rows of one save in any order. So a second message to the same workflow waits for the next save.
        var saves = _messages.GroupBy(message => message.Target).SelectMany(inbox => inbox.Select((message, place) => (message, place)))
            .GroupBy(item => item.place, item => item.message);
        foreach (var messages in saves)
        {
            engine.AddRange(messages);
            await engine.SaveChangesAsync(token);
        }
        // What is left has no message, such as the end of a cascade.
        await engine.SaveChangesAsync(token);
    }
}
