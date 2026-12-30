namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Builds the exact command and private input set exercised by the writer checks.</summary>
public static class TestTurns
{
    public static TurnCommit Continue(TurnCommit turn) => turn with { Command = new ContinueActor() };
    public static TurnCommit WithRecall(this TurnCommit turn, InboxKey key) =>
        turn with { FoundationSelfRecalls = new HashSet<InboxKey> { key } };
    public static TurnCommit WithRecallsOf(this TurnCommit turn, TurnCommit other) =>
        turn with { FoundationSelfRecalls = other.FoundationSelfRecalls };
    public static TurnCommit WithExternalValue(this TurnCommit turn, ReadOnlySpan<byte> bytes) =>
        turn with { FoundationValues = [new(bytes)] };
}
