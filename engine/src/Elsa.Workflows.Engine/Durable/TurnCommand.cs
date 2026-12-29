namespace Elsa.Workflows.Engine.Durable;

/// <summary>
/// What kind of turn a <see cref="TurnCommit"/> is, with what only that kind writes. The owner of the actor chooses it, and a
/// store handles it by its type.
/// </summary>
/// <remarks>
/// The set is closed: every command is sealed and the constructor is private protected, so only the engine and the assemblies
/// it names as friends (its stores and its tests) can add a kind, also if this type is made public. A store can therefore
/// handle each kind and refuse the rest. A public record would not be closed, because an abstract record has a protected
/// copy constructor.
/// </remarks>
internal abstract class TurnCommand
{
    private protected TurnCommand() { }
}

/// <summary>Refuses one message without a turn, for example the start of a workflow that no host can run.</summary>
internal sealed class RefuseInput(Message refused) : TurnCommand
{
    public Message Refused { get; } = refused;
}

/// <summary>Saves the result of a background job that ended while its actor is parked. The actor itself does not change.</summary>
internal sealed class SaveParkedJobResult(ParkedRootJobCompletion result) : TurnCommand
{
    public ParkedRootJobCompletion Result { get; } = result;
}
