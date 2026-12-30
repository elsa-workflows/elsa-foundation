namespace Elsa.Actors.Simulation;

public static class LandedSendingChecks
{
    // The store sees a landed sending even when the run has no workflow model.
    public static void Run(Action<bool, string> check)
    {
        var config = new Config(1, 1, Flaw.None);
        var world = new World(config) { Auto = true };
        var actor = world.Of(0, 0);
        var first = InstanceRef.In(0, "first");
        world.Apply(new("take", actor.Id));
        world.Apply(new("add", M: new("start", first, "add", Json.Write(new Add("one")), Start: Counter.Spec)));
        actor.PendingSendings.Add((first.Id, "key"));
        check(world.Settle() is null && world.Instances.ContainsKey(first.Id) && actor.PendingSendings.Count == 0 &&
            world.LandedKeys.Contains($"{first.Id}|key"), "a counter commit records its pending sending without a workflow model");

        world.Landed([("second", "key")]);
        check(world.Faults.Count == 0, "different actors may each send the same key");
        world.Landed([(first.Id, "key")]);
        check(world.Check() is { } fault && fault.StartsWith("N7 ", StringComparison.Ordinal),
            "without a workflow model, two landed turns of one actor cannot send the same key");

        var replay = new World(config);
        replay.Landed([(first.Id, "key")]);
        check(replay.Faults.Count == 0, "a replay starts with no landed keys");
        replay.Landed([("second", "key"), ("second", "key")]);
        check(replay.Check() is { } duplicate && duplicate.StartsWith("N7 ", StringComparison.Ordinal),
            "without a workflow model, one landed turn cannot send the same key twice");
    }
}
