using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>A workflow whose first step takes <paramref name="step"/>.</summary>
internal sealed class SlowStepActor(TimeSpan step) : ActorCore.IActorType
{
    public string Type => "slow-step";
    public bool Withholds(ActorCore.ActorHeader header) => false;
    public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
    public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => throw new NotSupportedException();
    public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => throw new NotSupportedException();

    public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
    {
        Thread.Sleep(step);     // on the owner's thread: one that waits here keeps the owner from its next step
        turn.State = "\"ready\"";
        return ValueTask.CompletedTask;
    }
}
