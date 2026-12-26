using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Durable;
using static Elsa.Workflows.Engine.Model.Scopes.Checks.ScopeRun;

namespace Elsa.Workflows.Engine.Model.Scopes.Checks;

/// <summary>Stored scopes come back as they were, and a stored state whose scopes make no sense is refused.</summary>
internal static class StoredScopeChecks
{
    private static NativeState Valid()
    {
        var state = new NativeState { Started = true, Next = 10 };
        state.Frames.Add("f1", new Frame { Id = "f1", Node = "owner" });
        state.Frames.Add("f2", new Frame { Id = "f2", Node = "borrower", Parent = "f1", LexicalScope = "s3" });
        state.LexicalScopes = new(StringComparer.Ordinal)
        {
            ["s3"] = new("f1", null, new() { ["total"] = Values.From(10) }),
            ["s4"] = new("f2", "s3", new() { ["counter"] = Values.From(1) })
        };
        state.Agenda.Add(new Work { Frame = "f5", Node = "work", Parent = "f2", LexicalScope = "s4" });
        return state;
    }

    public static IEnumerable<(string Name, Action Run)> All()
    {
        yield return ("a valid state comes back as it was", () =>
        {
            var data = Valid(); var json = Json.Write(data); var copy = Json.Read<NativeState>(json); LexicalScopes.Validate(copy);
            Check(Json.Write(copy) == json && copy.LexicalScopes!["s4"].Values["counter"]!.ToString() == "1" && copy.Frames["f2"].LexicalScope == "s3" && copy.Agenda[0].LexicalScope == "s4",
                "The stored scopes changed.");
        });
        var bad = new (string Name, Action<NativeState> Change, string Expected)[]
        {
            ("a step runs in its own scope", s => s.Frames["f2"].LexicalScope = "s4", "Invalid lexical scope frame reference."),
            ("the root step runs in a scope", s => s.Frames["f1"].LexicalScope = "s3", "Invalid lexical scope frame reference."),
            ("the owner of a scope is gone", s => s.LexicalScopes!["s4"] = s.LexicalScopes["s4"] with { Owner = "missing" }, "Lexical scope owner or values are missing."),
            ("the scope around a scope is gone", s => s.LexicalScopes!["s4"] = s.LexicalScopes["s4"] with { Parent = "missing" }, "Lexical scope is missing or inaccessible."),
            ("the scope around a scope belongs to a sibling", s => { Foreign(s); s.LexicalScopes!["s4"] = s.LexicalScopes["s4"] with { Parent = "s6" }; }, "Lexical scope is missing or inaccessible."),
            ("two scopes surround each other", s => { s.LexicalScopes!["s3"] = s.LexicalScopes["s3"] with { Parent = "s4" }; s.LexicalScopes["s4"] = s.LexicalScopes["s4"] with { Owner = "f1" }; }, "Lexical scope ancestry is cyclic."),
            ("a step is its own parent", s => s.Frames["f2"].Parent = "f2", "Lexical scope frame ancestry is cyclic."),
            ("scheduled work names a scope that is gone", s => s.Agenda[0].LexicalScope = "missing", "Lexical scope is missing or inaccessible."),
            ("the parent of scheduled work is gone", s => s.Agenda[0].Parent = "missing", "Lexical scope is missing or inaccessible."),
            ("a resumption names a scope", s => s.Agenda[0].Resume = true, "Invalid lexical scope work reference."),
            ("scheduled work without a parent names a scope", s => s.Agenda[0].Parent = null, "Invalid lexical scope work reference."),
            ("a step names a scope that is gone", s => s.Frames["f2"].LexicalScope = "missing", "Lexical scope is missing or inaccessible."),
            ("a step runs in a sibling's scope", s => { Foreign(s); s.Frames["f2"].LexicalScope = "s6"; }, "Lexical scope is missing or inaccessible."),
            ("a scope is null", s => s.LexicalScopes!["s4"] = null!, "Lexical scope owner or values are missing."),
            ("a scope has no values", s => s.LexicalScopes!["s4"] = s.LexicalScopes["s4"] with { Values = null! }, "Lexical scope owner or values are missing."),
            ("a scope has no owner", s => s.LexicalScopes!["s4"] = s.LexicalScopes["s4"] with { Owner = null! }, "Lexical scope owner or values are missing."),
            ("a scope has an empty id", s => s.LexicalScopes!.Add("", new("f1", null, [])), "Lexical scope owner or values are missing.")
        };
        foreach (var entry in bad) yield return (entry.Name, () => { var data = Valid(); entry.Change(data); Refuse(() => LexicalScopes.Validate(Json.Read<NativeState>(Json.Write(data))), entry.Expected); });
    }
    private static void Foreign(NativeState state)
    {
        state.Frames.Add("f6", new Frame { Id = "f6", Node = "sibling", Parent = "f1" });
        state.LexicalScopes!.Add("s6", new("f6", null, []));
    }
    private static void Refuse(Action action, string expected)
    {
        try { action(); }
        catch (InvalidOperationException e) when (e.Message == expected) { return; }
        throw new InvalidOperationException("The state was accepted, instead of refused with: " + expected);
    }
}
