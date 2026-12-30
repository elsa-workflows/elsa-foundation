namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Builds the exact command and private input set exercised by the writer checks.</summary>
public static class TestTurns
{
    public static TurnCommit Continue(TurnCommit turn, params Message[] inputs) => turn with { Command = new ContinueActor(inputs) };
    public static TurnCommit WithRecalls(this TurnCommit turn, params InboxKey[] keys) =>
        turn with { FoundationSelfRecalls = keys.ToHashSet() };
    public static TurnCommit WithRecallsOf(this TurnCommit turn, TurnCommit other) =>
        turn with { FoundationSelfRecalls = other.FoundationSelfRecalls };
}
