using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredPartition = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.PartitionEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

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
        var page = snapshot.Dialect.CanLimitPerRow ? PageOfTargets(Offered, partitions) : Page(Offered, partitions);
        return (
            from read in page
            from birth in snapshot.Engine.Set<RootBirthEntity>().Where(birth => birth.Actor == read.Target).DefaultIfEmpty()
            orderby read.Seq
            select new PolledMessage(read, birth)).AsNoTracking().ToListAsync(token);
    }

    private IQueryable<StoredMessage> Page(IQueryable<StoredMessage> offered, int[] partitions) => (
        from row in offered
        join partition in Partitions on row.Partition equals partition.Id
        where partitions.Contains(row.Partition) && row.Seen < partition.Epoch && row.Due <= until
        orderby row.Seq
        select row).Take(limit);

    /// <summary>
    /// The same page, without a look at every message that is due: it first finds enough workflows that have one, and then reads the first messages
    /// of those. A backlog in one partition can supply all the workflows that it looks for, so a full page says nothing about the other partitions:
    /// the worker then asks for fewer partitions at a time (<see cref="Elsa.Workflows.Engine.Durable.InboxRound"/>).
    /// </summary>
    private IQueryable<StoredMessage> PageOfTargets(IQueryable<StoredMessage> offered, int[] partitions)
    {
        // In the order in which the worker asks for them, which is where its round has come to. Without this sort PostgreSQL touches three
        // times as many pages for an idle owner of 1,024 partitions (pg-root-poll-plan).
        var first = partitions[0];
        var owned = Partitions.Where(partition => partitions.Contains(partition.Id))
            .OrderBy(partition => partition.Id < first ? 1 : 0).ThenBy(partition => partition.Id).Take(partitions.Length);
        // Messages without a delay and those with one each have their own order in the index, and neither waits for the other.
        var sent = owned.SelectMany(partition => offered.Where(row => row.Partition == partition.Id && row.Seen < partition.Epoch && row.Due <= 0)
            .OrderBy(row => row.Due).ThenBy(row => row.Seq).Take(limit), (partition, row) => new { partition.Id, partition.Epoch, row.Target }).Take(limit);
        var delayed = owned.SelectMany(partition => offered.Where(row => row.Partition == partition.Id && row.Seen < partition.Epoch &&
                row.Due > 0 && row.Due <= until)
            .OrderBy(row => row.Due).ThenBy(row => row.Seq).Take(limit), (partition, row) => new { partition.Id, partition.Epoch, row.Target }).Take(limit);
        return sent.Concat(delayed).Distinct().SelectMany(target => offered.Where(row => row.Partition == target.Id && row.Target == target.Target &&
                row.Seen < target.Epoch && row.Due <= until)
            .OrderBy(row => row.Seq).Take(limit))
            .OrderBy(row => row.Seq).Take(limit);
    }

    private IQueryable<StoredPartition> Partitions => snapshot.Engine.Set<StoredPartition>();

    /// <summary>Every pending message that a worker can handle once it is due.</summary>
    private IQueryable<StoredMessage> Offered
    {
        get
        {
            var births = snapshot.Engine.Set<RootBirthEntity>();
            var cascades = snapshot.Engine.Set<ChildCascadeEntity>();
            var waits = snapshot.Engine.Set<StoredWait>();
            var pending = Pending;
            // What a workflow takes in order of arrival once it is due. The results of its jobs have no place in this order.
            var due = pending.Where(other => (other.Row.InboxScope == InboxKey.FoundationOccurrenceScope || other.Row.InboxScope == RootSelfScope) &&
                other.Row.Due <= snapshot.Now);
            return (
                from message in pending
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
                    workflow != null && (row.InboxScope == InboxKey.FoundationOccurrenceScope || row.InboxScope == RootSelfScope || row.InboxScope == RootTimedJobScope) &&
                    // A workflow that ended tells its children first.
                    (row.Start == RootChildCascadeWire || !cascades.Any(cascade => cascade.Reference == workflow.Reference)) &&
                    // A parked workflow takes commands, and keeps what arrives without a caller that waits for an answer. Its family has to wait,
                    // but its parent can end it unless it still waits for something.
                    (workflow.ParkAt == null || message.IsCommand ||
                        row.InboxScope != RootTimedJobScope && workflow.ParkClearing == null && row.ReplyTo == null &&
                        (!message.IsFromFamily || endsChild && waitsForNothing)) &&
                    (row.Start == RootChildCascadeWire || workflow.Suspended && endsChild ||
                        // Nothing passes an earlier command.
                        !due.Any(earlier => earlier.Row.Partition == row.Partition && earlier.Row.Target == row.Target && earlier.Row.Seq < row.Seq &&
                            earlier.IsCommand) &&
                        (message.IsCommand
                            // On a parked workflow, a command also follows what the workflow still has to keep.
                            ? row.Due <= snapshot.Now && (workflow.ParkAt == null || workflow.ParkClearing != null || !due.Any(earlier =>
                                earlier.Row.Partition == row.Partition && earlier.Row.Target == row.Target && earlier.Row.Seq < row.Seq && earlier.Row.ReplyTo == null &&
                                (!earlier.IsFromFamily || earlier.IsEnd && earlier.Row.Sender == workflow.Parent && waitsForNothing)))
                            // A suspended workflow takes nothing but commands.
                            : !workflow.Suspended || workflow.Status != (int)InstanceStatus.Running))
                select row);
        }
    }

    // A filtered index covers the commands, and needs this range to be recognized.
    private IQueryable<PendingMessage> Pending => snapshot.Engine.Set<StoredMessage>().Where(row => !row.Done && row.EventMatch == null)
        .Select(row => new PendingMessage
        {
            Row = row,
            IsCommand = row.InboxScope == InboxKey.FoundationOccurrenceScope && string.Compare(row.Id, OperatorEnvelope.OccurrencePrefix) >= 0 &&
                string.Compare(row.Id, "operator0") < 0,
            IsFromFamily = row.InboxScope == InboxKey.FoundationOccurrenceScope && row.Start != null && row.Start.StartsWith(ChildWirePrefix),
            IsEnd = row.InboxScope == InboxKey.FoundationOccurrenceScope && row.Kind == Kinds.Terminate && row.Start != null &&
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
