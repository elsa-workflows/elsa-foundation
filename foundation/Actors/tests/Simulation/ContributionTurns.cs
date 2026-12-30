using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

/// <summary>Builds real turn buffers for provider checks, including invalid bindings.</summary>
public static class ContributionTurns
{
    public static TurnCommit Update<T>(InstanceRow prior, string state, ActorCore.IActorType actor,
        ReadOnlySpan<ContributionRule> supported, T data) where T : notnull
    {
        var next = prior.WithFoundationState(state) with { Revision = prior.Revision + 1 };
        var buffer = new TurnContributions.Builder();
        buffer.Add(ContributionRules.For(actor, supported)!, data);
        return new(prior.Id, next, prior.Revision, [], [], [], [], [], "updated") { Contributions = buffer.Seal(next) };
    }

    public static TurnCommit WithForeignRule<T>(TurnCommit turn, string actorType, T data) where T : notnull
    {
        var buffer = new TurnContributions.Builder();
        // Form a valid buffer for another declaration to exercise the provider's independent rejection.
        var foreign = new ContributionRules(actorType, [typeof(T)], ContributionRule.For<T>(item => item));
        buffer.Add(foreign, data);
        return turn with { Contributions = buffer.Seal(turn.Row!) };
    }
}
