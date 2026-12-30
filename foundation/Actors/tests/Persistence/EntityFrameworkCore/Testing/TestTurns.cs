namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Builds the exact command and private input set exercised by the writer checks.</summary>
public static class TestTurns
{
    public static TurnCommit Continue(TurnCommit turn, params Message[] inputs) => turn with { Command = new ContinueActor(inputs) };
    public static TurnCommit WithRecalls(this TurnCommit turn, params InboxKey[] keys) =>
        turn with { FoundationSelfRecalls = keys.ToHashSet() };
    public static TurnCommit WithRecallsOf(this TurnCommit turn, TurnCommit other) =>
        turn with { FoundationSelfRecalls = other.FoundationSelfRecalls };

    /// <summary>The same operator's command, as if the owner had decided it at another revision.</summary>
    public static TurnCommit DecidedAt(TurnCommit turn, long revision)
    {
        var apply = (ApplyOperatorCommand)turn.Command!;
        return turn with
        {
            Expected = revision, Row = turn.Row! with { Revision = revision + 1 },
            Command = new ApplyOperatorCommand(apply.Operator, revision) { CommandsOnly = apply.CommandsOnly }
        };
    }
}
