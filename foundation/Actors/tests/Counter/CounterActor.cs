using System.Text.Json;
using Elsa.Actors.Core;

namespace Elsa.Actors.Counter;

/// <summary>A receipt for each applied input, including the counter's own delayed increment.</summary>
public sealed record Increment(string Id, string? Token, int Ordinal);

public sealed class CounterActor(long delayMilliseconds = 100, bool recallOnTermination = false) : IActorType
{
    private sealed record Checkpoint(int Count, TimerSpec? Pending);

    public string Type => "counter";

    public bool Withholds(ActorHeader header) => false;

    public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
    {
        if (turn.Header.Status != ActorStatus.Running) return ValueTask.CompletedTask;

        var state = turn.State is { } saved ? Read(saved) : null;
        foreach (var message in turn.Inbox)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (message.Kind)
            {
                case Kinds.Start when state is null:
                    var due = checked(turn.Now + delayMilliseconds);
                    var id = turn.Send(turn.Header.Ref, "tick", dueAt: due);
                    state = new(0, new TimerSpec(id, "tick", null, due));
                    break;
                case Kinds.Terminate:
                    // The in-memory driver needs Recall. A composed root clears its own private timers on
                    // termination and rejects a second cleanup in that command.
                    if (recallOnTermination && state?.Pending is { } pending) turn.Recall(pending.Id);
                    turn.State = JsonSerializer.Serialize(new Checkpoint(state?.Count ?? 0, null));
                    turn.End(ActorStatus.Cancelled);
                    return ValueTask.CompletedTask;
                case "add" when state is not null:
                case "tick" when state?.Pending is { } timer && message.Id == timer.Id &&
                                 message.Sender == turn.Header.Ref && turn.Now >= timer.Due:
                    state = new(checked(state.Count + 1), message.Kind == "tick" ? null : state.Pending);
                    turn.Record(new Increment(message.Id, message.Payload, state.Count));
                    break;
            }
        }

        turn.State = JsonSerializer.Serialize(state ?? throw new InvalidOperationException("The counter has not started."));
        return ValueTask.CompletedTask;
    }

    public RestorePlan RestoreWaits(ActorHeader header, string state) =>
        new(Read(state).Pending is { } timer ? [timer] : [], [], []);

    public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The counter schedules no jobs.");

    public long TerminalGrowth(ActorHeader header, string state) => 0;

    public bool ProtectsDeletion(ActorHeader header, string state, long now) => false;

    private static Checkpoint Read(string state) =>
        JsonSerializer.Deserialize<Checkpoint>(state) ?? throw new JsonException("Missing counter checkpoint.");
}
