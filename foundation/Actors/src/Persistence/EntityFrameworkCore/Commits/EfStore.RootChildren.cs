using Contract = Elsa.Actors.Core;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    internal ProtectChildBirthsAsync? ProtectChildBirths { get; init; }
    private byte[]? _rootChildIssuanceKey;
    private bool _takesAttachedTestRuns;
    private Func<string, CreationAddress, string>? _rootChildReference;
    private Func<string, string>? _rootChildMessageHandle;

    internal sealed record RootChildStart(string Reference, Message Creator);

    internal sealed record RootChildEffects(string ParentReference, string? Children, RootChildStart[] Starts, Message[] Inputs, Message? Notice,
        IReadOnlyList<PendingChildBirth>? PendingBirths)
    {
        internal RootChildCascade? Cascade { get; init; }
        internal RootCascadeJobPage? JobPage { get; init; }

        /// <summary>Whether the host still has to protect the workflows that the new children run.</summary>
        internal bool AwaitsProtection { get; set; } = PendingBirths is not null;
    }

    private RootChildEffects? PrepareRootChildEffects(WorkerRoot root, InstanceRow row, IReadOnlyList<Message> sends,
        PartitionFence? fence = null)
    {
        if (_rootChildReference is not { } reference) return null;
        var starts = new List<RootChildStart>();
        var inputs = new List<Message>();
        Message? notice = null;
        foreach (var message in sends)
        {
            if (message.BindFoundationChild)
            {
                if (message is not { Kind: Kinds.Start, Start: { Creation: { Generation: 1, Previous: 0 } } start, TargetCreation: 1 } ||
                    message.InboxScope != InboxKey.ChildCreatorScope || message.Sender != root.Actor || message.SenderCreation != 1 ||
                    start.Parent is not null && (start.Parent != root.Actor || start.ParentCreation != 1) ||
                    start.Parent is null && start.ParentCreation != 0 || message.Target.Partition != root.Partition ||
                    !message.Target.ChildAddress || !CreationProtocol.IsPhysicalAddress(message.Target.Id))
                    throw new RootShapeRefusal();
                var child = new CreationAddress(message.Target.Id, 1);
                starts.Add(new(reference(root.Tenant, child), (message with { StorageId = "root:" + child.Id, Payload = start.Input })
                    .WithInboxScope(0)));
            }
            else if (message.CascadeOrigin)
            {
                if (message is not { Kind: Kinds.Terminate, HasIssuedTicket: true, TargetCreation: 1, SenderCreation: 1,
                        Start: null, Payload: null, Due: null, KeepUntil: null, ReplyTo: null } || message.Sender != root.Actor ||
                    _rootChildMessageHandle is not { } issue) throw new RootShapeRefusal();
                var receiver = reference(root.Tenant, new(message.Target.Id, 1));
                var id = issue("cascade:" + message.Id);
                inputs.Add(message with { Id = id, StorageId = ChildRows.Occurrence(receiver, id) });
            }
            else if (message.FoundationRootChildInput)
            {
                if (!message.ActorAuthored || !FoundationSelfSend.IsHandle(message.Id) ||
                    !(FoundationMetadataLimits.IsOrdinaryKind(message.Kind) || message.Kind == Kinds.Terminate && message.Payload is null) ||
                    message.Due is not null || message.TargetCreation != 1 || message.Sender != root.Actor || message.SenderCreation != 1 ||
                    message.InboxKey != InboxKey.Issued(CreationAddress.Origin(root.Actor, 1) + "#" + message.Id))
                    throw new RootShapeRefusal();
                var child = new CreationAddress(message.Target.Id, 1);
                inputs.Add(message with { StorageId = ChildRows.Occurrence(reference(root.Tenant, child), message.Id) });
            }
            else if (message.Kind == Kinds.ChildFinished)
            {
                if (notice is not null || row.Parent is null || row.Parent != message.Target.Id ||
                    message.TargetCreation != row.ParentCreation || message.Sender != row.Id || message.SenderCreation != row.Creation ||
                    message.Id != CreationProtocol.TerminalNoticeId(row.Id, row.Creation, row.Revision) || message.Payload is null)
                    throw new RootShapeRefusal();
                notice = message with { StorageId = ChildRows.Occurrence(reference(root.Tenant, new(row.Parent, row.ParentCreation)), message.Id) };
            }
            else throw new RootShapeRefusal();
        }
        var pending = ProtectChildBirths is not null && starts.Count > 0
            ? PrepareChildBirthProtection(root, row, fence ?? throw new RootShapeRefusal(), starts)
            : null;
        return new(root.Reference, row.Children, starts.ToArray(), inputs.ToArray(), notice, pending);
    }

    private PendingChildBirth[] PrepareChildBirthProtection(WorkerRoot parent, InstanceRow row, PartitionFence fence, List<RootChildStart> starts)
    {
        var key = _rootChildIssuanceKey ?? throw new RootShapeRefusal();
        return starts.Select(child =>
        {
            var creator = child.Creator;
            var spec = creator.Start!;
            var fingerprint = CreationProtocol.Fingerprint(spec, creator.Kind, creator.Payload) ?? throw new RootShapeRefusal();
            var birth = new FoundationChildIssuance(parent.Tenant, parent.Actor, parent.Fingerprint, row.Revision, creator.Target.Id, fingerprint);
            return new PendingChildBirth(parent.Tenant, new Contract.ActorRef(child.Reference), spec.Model, spec.Definition,
                FoundationChildIssuance.Issue(key, birth, fence))
            {
                Parent = _takesAttachedTestRuns && spec.Parent is not null && row.FoundationDispatchHeader is { } header
                    ? new(new(parent.Reference), row.Model, header.Header.TypeData, IsRoot: row.Parent is null)
                    : null
            };
        }).ToArray();
    }

    private Task<bool> ProtectPreparedChildBirthsAsync(RootCheckpoints checkpoints, CancellationToken token)
    {
        if (ProtectChildBirths is null) return Task.FromResult(true);
        var prepared = checkpoints.Commands.Select(command => command switch
        {
            FirstRootCheckpoint first => first.ChildEffects,
            RootTurnCheckpoint turn => turn.ChildEffects,
            RootPark park => park.ChildEffects,
            _ => null
        }).OfType<RootChildEffects>().Where(children => children.PendingBirths is not null).ToArray();
        return ProtectRootChildEffectsAsync(prepared, token);
    }

    private async Task<bool> ProtectRootChildEffectsAsync(RootChildEffects[] prepared, CancellationToken token)
    {
        if (prepared.Length == 0 || ProtectChildBirths is not { } protect) return true;

        // Preparation has disposed its read transactions. No Foundation locks span this host callback.
        var births = Array.AsReadOnly(prepared.SelectMany(children => children.PendingBirths!).ToArray());
        var result = await protect(births, token);
        token.ThrowIfCancellationRequested();
        switch (result)
        {
            case ChildBirthProtectionOutcome.Protected:
                foreach (var children in prepared) children.AwaitsProtection = false;
                return true;
            case ChildBirthProtectionOutcome.Stale:
                return false;
            case ChildBirthProtectionOutcome.Refused:
                throw new StoreException(Failure.Definite, "The host could not protect a child executable selection.");
            case ChildBirthProtectionOutcome.Retry:
                throw new StoreException(Failure.Transient, "The host will retry child executable protection.");
            default:
                throw new InvalidOperationException("The child birth protector returned an unknown outcome.");
        }
    }

    private static PreparedRoot WithRootChildEffects(PreparedRoot prepared, RootChildEffects? children, string? parent)
    {
        if (children is null) return prepared;
        var first = (FirstRootCheckpoint)prepared.Checkpoint;
        return prepared with
        {
            Checkpoint = first with { Row = first.Row with { Parent = parent, Children = children.Children }, ChildEffects = children }
        };
    }
}
