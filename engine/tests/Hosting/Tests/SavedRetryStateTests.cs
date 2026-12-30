using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Model;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A run refuses saved retry state that does not describe the item an operator retried.</summary>
public sealed class SavedRetryStateTests
{
    [Fact]
    public void A_pending_item_and_an_accepted_retry_survive_a_reload()
    {
        foreach (var state in new[] { Pending(), Scheduled(), Started() })
        {
            var json = JsonSerializer.Serialize(state);
            var reloaded = JsonSerializer.Deserialize<NativeState>(json)!;
            LexicalScopes.Validate(reloaded);
            NativeInterventions.Validate(reloaded);
            Assert.Equal(json, JsonSerializer.Serialize(reloaded));
        }
    }

    public static TheoryData<string> PendingChanges => [.. PendingRefusals.Keys];

    [Theory]
    [MemberData(nameof(PendingChanges))]
    public void A_pending_item_with_changed_state_is_refused(string change)
    {
        var (apply, message) = PendingRefusals[change];
        var state = Pending();
        apply(state);

        Assert.Equal(message, Assert.ThrowsAny<Exception>(() => NativeInterventions.Validate(state)).Message);
    }

    private static readonly Dictionary<string, (Action<NativeState> Apply, string Message)> PendingRefusals = new()
    {
        ["no retry profile"] = (s => s.InterventionEnabled = false, "Native recovery data requires a selective retry."),
        ["not started"] = (s => s.Started = false, "Invalid native intervention profile state."),
        ["ephemeral"] = (s => s.Mode = Modes.Ephemeral, "Invalid native intervention profile state."),
        ["no operation key"] = (s => s.Frames["f"].OperationKey = null, "Invalid native pinned-input ownership."),
        ["empty operation key"] = (s => s.Frames["f"].OperationKey = "", "Invalid native pinned-input ownership."),
        ["no inputs"] = (s => s.Frames["f"].RecoveryInputs = null, "Invalid native pinned-input ownership."),
        ["another outcome"] = (s => s.Frames["f"].Intervention = s.Frames["f"].Intervention! with { Outcome = "Open" }, "Invalid native intervention ownership."),
        ["a later version"] = (s => s.Frames["f"].Intervention = s.Frames["f"].Intervention! with { Version = 2 }, "Unsupported native intervention version."),
        ["not selective"] = (s => s.Frames["f"].SelectiveRetry = false, "Native recovery data requires a selective retry."),
        ["no parent"] = (s => s.Frames["f"].Parent = null, "Invalid native intervention ownership."),
        ["parent gone"] = (s => s.Frames.Remove("p"), "Invalid native intervention ownership."),
        ["still waiting"] = (s => s.Waits.Add("w", new("f", "event", "event:stale")), "Invalid native intervention ownership."),
        ["with a child"] = (s => s.Frames.Add("c", new() { Id = "c", Parent = "f", Node = "child" }), "Invalid native intervention ownership."),
        ["one incident twice"] = (s => s.Frames.Add("g", new() { Id = "g", Parent = "p", Node = "other", SelectiveRetry = true, RecoveryInputs = [], OperationKey = "other",
            Intervention = s.Frames["f"].Intervention }), "Invalid native intervention ownership.")
    };

    public static TheoryData<string> ScheduledChanges => [.. ScheduledRefusals.Keys];

    [Theory]
    [MemberData(nameof(ScheduledChanges))]
    public void A_scheduled_retry_that_differs_from_the_item_is_refused(string change)
    {
        var (apply, message) = ScheduledRefusals[change];
        var state = Scheduled();
        apply(state);

        Assert.Equal(message, Assert.Throws<InvalidOperationException>(() => NativeInterventions.Validate(state)).Message);
    }

    private const string ChangedWork = "Invalid native successor work provenance.";

    private static readonly Dictionary<string, (Action<NativeState> Apply, string Message)> ScheduledRefusals = new()
    {
        ["no receipt"] = (s => s.Retries = null, "Missing native retry lineage."),
        ["the item's own id"] = (s => s.Retries!["operator"] = s.Retries["operator"] with { Successor = "f" }, "Invalid native retry lineage."),
        ["no parent"] = (s => s.Retries!["operator"].Source.Parent = null, "Invalid native retry lineage."),
        ["another outcome"] = (s => s.Retries!["operator"].Source.Intervention = s.Retries["operator"].Source.Intervention! with { Outcome = "Open" },
            "Invalid native intervention ownership."),
        ["operation key"] = (s => s.Agenda[0].OperationKey = "different", ChangedWork),
        ["input"] = (s => s.Agenda[0].RecoveryInputs!["value"] = 99, ChangedWork),
        ["workflow"] = (s => s.Agenda[0].WorkflowDescriptionHash = "different", ChangedWork),
        ["loop item"] = (s => s.Agenda[0].Scope!["currentItem"] = 99, ChangedWork),
        ["no scope"] = (s => s.Agenda[0].LexicalScope = null, ChangedWork),
        ["another scope"] = (s => s.Agenda[0].LexicalScope = "other", ChangedWork),
        ["attempt"] = (s => s.Agenda[0].Attempt = 2, ChangedWork)
    };

    [Theory]
    [InlineData("loop item")]
    [InlineData("no scope")]
    [InlineData("another scope")]
    public void A_started_retry_that_differs_from_the_item_is_refused(string change)
    {
        var state = Started();
        var frame = state.Frames["fresh"];
        if (change == "loop item") frame.Scope!["currentItem"] = 99;
        else frame.LexicalScope = change == "no scope" ? null : "other";

        var refusal = Assert.Throws<InvalidOperationException>(() => NativeInterventions.Validate(state));
        Assert.Equal("Invalid native successor frame provenance.", refusal.Message);
    }

    private static NativeState Pending()
    {
        var state = new NativeState { Started = true, InterventionEnabled = true };
        state.Frames.Add("p", new() { Id = "p", Node = "parent" });
        state.Frames.Add("f", new()
        {
            Id = "f", Node = "leaf", Parent = "p", OperationKey = "operation", SelectiveRetry = true,
            RecoveryInputs = new() { ["value"] = 17 }, WorkflowDescriptionHash = "hash",
            Scope = new() { ["currentItem"] = 7 }, LexicalScope = "borrowed",
            Intervention = new("incident", new("dependency", "unavailable"))
        });
        state.LexicalScopes = new() { ["borrowed"] = new("p", null, []), ["other"] = new("p", null, []) };
        return state;
    }

    private static NativeState Scheduled()
    {
        var state = Pending();
        state.Frames.Remove("f", out var source);
        state.Retries = new() { ["operator"] = new(new("operator", "f", "incident", "repaired"), source!, "fresh") };
        state.Agenda.Add(new()
        {
            Frame = "fresh", Node = "leaf", Parent = "p", RetrySource = "f", OperationKey = source!.OperationKey, SelectiveRetry = true,
            RecoveryInputs = (JsonObject)source.RecoveryInputs!.DeepClone(), WorkflowDescriptionHash = "hash",
            Scope = new() { ["currentItem"] = 7 }, LexicalScope = "borrowed"
        });
        return state;
    }

    private static NativeState Started()
    {
        var state = Scheduled();
        var work = Assert.Single(state.Agenda);
        state.Agenda.Clear();
        state.Frames.Add("fresh", new()
        {
            Id = "fresh", Node = work.Node!, Parent = work.Parent, RetrySource = work.RetrySource, OperationKey = work.OperationKey, SelectiveRetry = true,
            RecoveryInputs = work.RecoveryInputs, WorkflowDescriptionHash = work.WorkflowDescriptionHash, Scope = work.Scope, LexicalScope = work.LexicalScope
        });
        return state;
    }
}
