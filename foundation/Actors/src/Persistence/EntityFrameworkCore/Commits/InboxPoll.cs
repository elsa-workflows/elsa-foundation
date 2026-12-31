using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;
using StoredPartition = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.PartitionEntity;
using StoredWait = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.SubscriptionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Finds the messages that a worker can handle next: those that are due and that their workflow takes in its present state.</summary>
/// <param name="until">Messages that become due before this time are read too, so that the worker has them when they do.</param>
/// <param name="limit">The number of messages to read at most.</param>
internal sealed class InboxPoll(StoreSnapshot snapshot, long until, int limit)
{
    /// <summary>
    /// The messages in <paramref name="partitions"/> that their owner has not read yet, in the order in which they arrived. No message is
    /// left out while a later one of the same workflow is read.
    /// </summary>
    internal Task<List<PolledMessage>> ReadAsync(int[] partitions, CancellationToken token)
    {
        var page = snapshot.Dialect.CanLimitPerRow ? PageOfTargets(partitions) : Page(partitions);
        return (
            from read in page
            from birth in snapshot.Engine.Set<RootBirthEntity>().Where(birth => birth.Actor == read.Target).DefaultIfEmpty()
            orderby read.Seq
            select new PolledMessage(read, birth)).AsNoTracking().ToListAsync(token);
    }

    private IQueryable<StoredMessage> Page(int[] partitions) => (
        from row in Offered(snapshot.Engine.Set<StoredMessage>())
        join partition in Partitions on row.Partition equals partition.Id
        where partitions.Contains(row.Partition) && row.Seen < partition.Epoch && row.Due <= until
        orderby row.Seq
        select row).Take(limit);

    /// <summary>
    /// The same page, without a look at every message that is due: it first finds enough workflows that have one, and then reads the first messages
    /// of those. It looks at the partitions from an arbitrary one on, because a backlog in one of them can supply all the workflows that it looks for.
    /// </summary>
    private IQueryable<StoredMessage> PageOfTargets(int[] partitions)
    {
        var byDue = Offered(snapshot.Dialect.MessagesByDue(snapshot.Engine));
        var byTarget = Offered(snapshot.Dialect.MessagesByTarget(snapshot.Engine));
        var first = partitions[Random.Shared.Next(partitions.Length)];
        // Most partitions have no messages, and one can have thousands. PostgreSQL then takes them all for full ones and reads the whole table for each
        // of them. So the empty ones go first, in the order of an index that finds the first message at once.
        var pending = snapshot.Dialect.MessagesByDue(snapshot.Engine).Where(row => !row.Done && row.Due <= until);
        var owned = Partitions.Where(partition => partitions.Contains(partition.Id))
            .OrderBy(partition => partition.Id < first ? 1 : 0).ThenBy(partition => partition.Id).Take(partitions.Length)
            .Where(partition => pending.Where(row => row.Partition == partition.Id)
                .OrderBy(row => row.Partition).ThenBy(row => row.Due).ThenBy(row => row.Seq).Select(row => (long?)row.Seq).FirstOrDefault() != null);
        // MySQL also applies the limit of a join to its ordered side before it joins, so it would skip the messages of later partitions.
        var enough = Math.Max(limit, partitions.Length);
        // Messages without a delay and those with one each have their own order in the index, and neither waits for the other.
        // MySQL reads in the order of an index, and then stops at the limit, only when the order also names the partition and the workflow, although
        // each has one value here.
        var sent = owned.SelectMany(partition => byDue.Where(row => row.Partition == partition.Id && row.Seen < partition.Epoch && row.Due <= 0)
                .OrderBy(row => row.Partition).ThenBy(row => row.Due).ThenBy(row => row.Seq).Take(limit),
            (partition, row) => new { partition.Id, partition.Epoch, row.Target }).Take(enough);
        var delayed = owned.SelectMany(partition => byDue.Where(row => row.Partition == partition.Id && row.Seen < partition.Epoch &&
                    row.Due > 0 && row.Due <= until)
                .OrderBy(row => row.Partition).ThenBy(row => row.Due).ThenBy(row => row.Seq).Take(limit),
            (partition, row) => new { partition.Id, partition.Epoch, row.Target }).Take(enough);
        return sent.Concat(delayed).Distinct().SelectMany(target => byTarget.Where(row => row.Partition == target.Id && row.Target == target.Target &&
                row.Seen < target.Epoch && row.Due <= until)
            .OrderBy(row => row.Partition).ThenBy(row => row.Target).ThenBy(row => row.Seq).Take(limit))
            .OrderBy(row => row.Seq).Take(limit);
    }

    private IQueryable<StoredPartition> Partitions => snapshot.Engine.Set<StoredPartition>();

    /// <summary>The pending ones of <paramref name="messages"/> that a worker can handle once they are due.</summary>
    private IQueryable<StoredMessage> Offered(IQueryable<StoredMessage> messages)
    {
        var births = snapshot.Engine.Set<RootBirthEntity>();
        var cascades = snapshot.Engine.Set<ChildCascadeEntity>();
        var waits = snapshot.Engine.Set<StoredWait>();
        // What a workflow takes in order of arrival once it is due. The results of its jobs have no place in this order.
        var due = Pending(snapshot.Dialect.MessagesByTarget(snapshot.Engine)).Where(other => other.Row.Due <= snapshot.Now &&
            (other.Row.InboxScope == InboxKey.OccurrenceScope || other.Row.InboxScope == RootSelfScope));
        var commands = Pending(snapshot.Dialect.CommandsByTarget(snapshot.Engine)).Where(other => other.IsCommand && other.Row.Due <= snapshot.Now);
        return (
            from message in Pending(messages)
            let row = message.Row
            from workflow in snapshot.Engine.Set<StoredActor>()
                .Where(workflow => workflow.Id == row.Target && workflow.Partition == row.Partition && workflow.Reference != null && !workflow.Retired)
                .DefaultIfEmpty()
            let endsChild = message.IsEnd && row.Sender == workflow.Parent
            let waitsForNothing = workflow.CustomHandles == null && !waits.Any(wait => wait.Actor == workflow.Id)
            where
                // An event to publish, and the message that starts a workflow.
                row.InboxScope == RootPublicEventTicket.Scope && row.Kind == Kinds.Publish ||
                row.InboxScope == 0 && births.Any(birth => birth.Actor == row.Target && birth.Partition == row.Partition && birth.Creator == row.Id) ||
                workflow != null && (row.InboxScope == InboxKey.OccurrenceScope || row.InboxScope == RootSelfScope || row.InboxScope == RootTimedJobScope) &&
                // A workflow that ended tells its children first.
                (row.Start == RootChildCascadeWire || !cascades.Any(cascade => cascade.Reference == workflow.Reference)) &&
                // A parked workflow takes commands, and keeps what arrives without a caller that waits for an answer. Its family has to wait,
                // but its parent can end it unless it still waits for something.
                (workflow.ParkAt == null || message.IsCommand ||
                    row.InboxScope != RootTimedJobScope && workflow.ParkClearing == null && row.ReplyTo == null &&
                    (!message.IsFromFamily || endsChild && waitsForNothing)) &&
                (row.Start == RootChildCascadeWire || workflow.Suspended && endsChild ||
                    (message.IsCommand
                        // On a parked workflow, a command also follows what the workflow still has to keep.
                        ? row.Due <= snapshot.Now && (workflow.ParkAt == null || workflow.ParkClearing != null || !due.Any(earlier =>
                            earlier.Row.Partition == workflow.Partition && earlier.Row.Target == workflow.Id && earlier.Row.Seq < row.Seq && earlier.Row.ReplyTo == null &&
                            (!earlier.IsFromFamily || earlier.IsEnd && earlier.Row.Sender == workflow.Parent && waitsForNothing)))
                        // A suspended workflow takes nothing but commands.
                        : !workflow.Suspended || workflow.Status != (int)InstanceStatus.Running) &&
                    // Nothing passes an earlier command. This comes last and names the workflow, not the message, or MySQL would test it for messages
                    // that the other conditions leave out.
                    !commands.Any(earlier => earlier.Row.Partition == workflow.Partition && earlier.Row.Target == workflow.Id && earlier.Row.Seq < row.Seq))
            select row);
    }

    // A filtered index covers the commands, and needs this range to be recognized.
    private static IQueryable<PendingMessage> Pending(IQueryable<StoredMessage> messages) => messages.Where(row => !row.Done && row.EventMatch == null)
        .Select(row => new PendingMessage
        {
            Row = row,
            IsCommand = row.InboxScope == InboxKey.OccurrenceScope && string.Compare(row.Id, OperatorEnvelope.OccurrencePrefix) >= 0 &&
                string.Compare(row.Id, "operator0") < 0,
            IsFromFamily = row.InboxScope == InboxKey.OccurrenceScope && row.Start != null && row.Start.StartsWith(ChildWirePrefix),
            IsEnd = row.InboxScope == InboxKey.OccurrenceScope && row.Kind == Kinds.Terminate && row.Start != null &&
                row.Start.StartsWith(RootChildInputPrefix)
        });

    private sealed class PendingMessage
    {
        public required StoredMessage Row { get; init; }

        /// <summary>Whether an operator sent it.</summary>
        public required bool IsCommand { get; init; }

        /// <summary>Whether its parent or one of its children sent it.</summary>
        public required bool IsFromFamily { get; init; }

        /// <summary>Whether it ends a child, if its sender is the parent.</summary>
        public required bool IsEnd { get; init; }
    }
}

/// <summary>A message that waits, with what the store knows about the start of its workflow, if it is for one.</summary>
internal sealed record PolledMessage(StoredMessage Message, RootBirthEntity? Birth);
