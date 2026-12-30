using Elsa.Actors.Admissions;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Observe the commands the owner actually prepared and submit malformed variants to the same store.</summary>
public static class ParkedOperatorCommands
{
    public const int HeldCallerLimit = OperatorAdmission.HeldCallerLimit;
    public const int PageRows = ParkLimits.PageRows;
    public const int RecoveryBytes = ParkRecoveryCredit.LimitBytes;
    public const int MaxProtectionRefusals = FoundationRootParkFacts.MaxProtectionRefusals;
    public static string ProtectionStopped(string operation, long cleared) => FoundationRootParkFacts.ProtectionStopped(operation, cleared);
    public static string Unavailable(string operation) => OperatorRefusal.Unavailable.Entry(operation);
    public static object? Answer(Reply reply) => reply.Item is CreationResult result ? result.Result : reply.Item;

    public static bool HasOperator(this Message message) => message.Operator is not null;
    public static bool HasOperatorWithoutSelection(this Message message) => message.Operator is { Selection: null };
    public static (int Rows, bool Fits)? ParkPage(this Message message) =>
        message.Operator?.RootParkFacts is { } facts ? (facts.Page.Rows, facts.Page.Fits) : null;

    public static TurnCommit AsDeletion(this TurnCommit turn, Message command) => turn with { Command = new DeleteActor(command, turn.Expected!.Value) };
    public static bool IsShapeRefusal(NotSupportedException error) => error is StoreShapeRefusal;

    // Apply the upgraded state and header to the same checkpoint the owner loaded. The provider must check the complete write.
    public static TurnCommit Terminate(InstanceRow stored, Message command, string state, string typeData, IReadOnlyDictionary<string, string> labels)
    {
        var change = new FoundationHeaderChange(typeData, labels);
        var expanded = stored.WithFoundationState(state) with
        {
            Status = InstanceStatus.Cancelled, Revision = stored.Revision + 1,
            FoundationDispatchHeader = stored.FoundationDispatchHeader! with { Header = change }
        };
        return new(stored.Id, expanded, stored.Revision, [], [command.InboxKey], [], [], [], """["end"]""", Unsubscribe: true)
            { Command = new ApplyOperatorCommand(command, stored.Revision), Header = change };
    }

    public static bool OpensNewPark(this TurnCommit turn) => turn.OpensPark;
    public static bool ContinuesPark(this TurnCommit turn, short reason) =>
        !turn.OpensPark && turn.FoundationKept is { Count: > 0 } kept && kept.Values.All(value => (short)value == reason) &&
        (turn.Journal is null) == (reason == (short)ParkKeepReason.Arrived);

    public static Message? OperatorInput(this TurnCommit turn) => turn.Command?.Operator;
    public static string? OperatorKind(this TurnCommit turn) => turn.Command?.Operator?.Kind;
    public static string? OperatorId(this TurnCommit turn) => turn.Command?.Operator?.Id;
    public static bool ClearsPark(this TurnCommit turn) => turn.Command!.Operator!.Operator!.RootParkClear;
    public static (string Tenant, string Reference)? OpeningPark(this CommitBatch batch) =>
        batch.Turns.SingleOrDefault(turn => turn.OpensPark) is { Row.FoundationDispatchHeader: { } header }
            ? (header.Tenant, header.Reference) : null;

    public enum Kind { Start, Continue, Apply, Settle, Delete, Park, Recover, Refuse, EndPark }

    /// <summary>A kind of turn that no store handles.</summary>
    private sealed class UnknownCommand : TurnCommand;

    public static async ValueTask<Committed> CheckAndCommitAsync(StoreProbe store, CommitBatch batch, List<Kind> refused, CancellationToken token)
    {
        foreach (var turn in batch.Turns)
        {
            // Every turn goes without its command first, and as a kind the store does not know. Then as the kind next to
            // its own: a park as the park of a start in memory, which is written with that start and not here, a start
            // as a later turn and the reverse, and an operator's command as a turn that no operator asked for.
            List<(TurnCommand? Command, string Described)> wrong =
                [(null, "without its command"), (new UnknownCommand(), "as a kind the store does not know")];
            switch (turn.Command)
            {
                case ParkActor park:
                    wrong.Add((new ParkActor(park.Inputs)
                    {
                        Opens = park.Opens, Reason = park.Reason, Returned = park.Returned, Unpublished = park.Unpublished, InMemoryStart = new(null, [])
                    }, "as the park of a start in memory"));
                    break;
                case StartActor: wrong.Add((new ContinueActor([.. turn.Consumed.Select(key => new Message(key.Id, new(turn.Instance), Kinds.Start))]), "as a later turn")); break;
                case ContinueActor next: wrong.Add((new StartActor(next.Inputs[0]), "as a first turn")); break;
                case ApplyOperatorCommand apply: wrong.Add((new ContinueActor([apply.Operator]), "as a turn that no operator asked for")); break;
            }
            foreach (var (command, described) in wrong)
            {
                var changed = batch with { Turns = [.. batch.Turns.Select(other => ReferenceEquals(other, turn) ? turn with { Command = command } : other)] };
                try
                {
                    await store.WorkerStore.CommitAsync(changed, token);
                    throw new InvalidOperationException($"A {turn.Command!.GetType().Name} turn committed {described}.");
                }
                catch (StoreShapeRefusal) { }
            }
            // Reached only when the store refused every wrong form of this turn.
            refused.Add(turn.Command switch
            {
                StartActor => Kind.Start,
                ContinueActor => Kind.Continue,
                ApplyOperatorCommand => Kind.Apply,
                SettleWithoutTurn => Kind.Settle,
                DeleteActor => Kind.Delete,
                ParkActor => Kind.Park,
                RecoverParkedActor => Kind.Recover,
                RefuseOperatorCommand => Kind.Refuse,
                EndParkedActor => Kind.EndPark,
                _ => throw new InvalidOperationException($"Unexpected command {turn.Command?.GetType().Name}.")
            });
        }
        return await store.WorkerStore.CommitAsync(batch, token);
    }
}
