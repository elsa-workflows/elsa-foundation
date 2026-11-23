using Contract = Kernel.Foundation.Contracts;
using Durable = Kernel.Durable;

namespace Kernel.Foundation.InMemory;

internal sealed partial class ActorAdapter
{
    // The provider supplies the authoritative creator or authenticated result and its
    // bound public header. Stage only effects this version of the physical writer supports.
    internal static async ValueTask<Durable.TurnCommit> StageRootJobTurnAsync(Contract.IActorType actor,
        Durable.Worker owner, Contract.ActorHeader header, Durable.InstanceRow? row, Durable.Message message, CancellationToken token)
    {
        if (header.Type != actor.Type || header.Status != Contract.ActorStatus.Running || actor.Withholds(header) ||
            message.TargetCreation != 1 || (row is null
                ? message is not { Kind: Durable.Kinds.Start, Start: { Creation.Generation: 1, Parent: null }, Sender: null }
                : message is not { Kind: Durable.Kinds.JobFinished, FoundationJobResult: true, StorageId: not null }
                    || row.Id != message.Target.Id || row.Creation != message.TargetCreation || message.Sender != row.Id ||
                    message.SenderCreation != row.Creation || row.Model != header.Type))
            throw new NotSupportedException("The supplied occurrence cannot enter this running root job turn.");
        var delivery = new Durable.Delivery(message, 0) { Durable = true };
        var input = new Durable.TurnInput(owner, new Durable.Slot { Loaded = true, Row = row },
            message.Target.Id, [delivery], 0, message.Start, 0);
        var turn = new ActorTurn(null, input, header, null);
        await actor.TurnAsync(turn, token);
        var outcome = turn.Seal();
        if (outcome.Row?.Status != Durable.InstanceStatus.Running || outcome.Consumed is not [var consumed] || consumed != delivery ||
            outcome.Sent.Any(item => item.Kind != Durable.Kinds.Job || row is not null) ||
            outcome.Held.Count != 0 || outcome.Cancelled.Count != 0 || outcome.Subscribed.Count != 0 ||
            outcome.Unsubscribed.Count != 0 || outcome.Replied.Count != 0 || outcome.Emitted.Count != 0 ||
            outcome.Unsubscribe || outcome.Delete || outcome.InMemory || outcome.FoundationCascade is not null)
            throw new NotSupportedException("This root writer stages a running checkpoint, job tickets at birth and one consumed input.");
        var nextHeader = header with { TypeData = outcome.FoundationHeader?.TypeData ?? header.TypeData,
            Labels = outcome.FoundationHeader?.Labels ?? header.Labels };
        ValidateTerminalEnvelope(actor, outcome.Row, nextHeader);
        return new(outcome.Instance, outcome.Row, outcome.Expected, [delivery.Message.InboxKey], [], outcome.Sent.ToArray(), [], [], outcome.Journal)
            { FoundationHeader = outcome.FoundationHeader };
    }
}
