using System.Text.Json.Nodes;
using ElsaScript;

namespace Example.Resilience;

/// <summary>All policy and lowering live in this package. The host supplies only public syntax and types.</summary>
public sealed class Resilience : IScriptExtension
{
    public void Register(Catalog catalog)
    {
        var options = Shape.Record(new() { ["attempts"] = new("Int"), ["delay"] = new("Duration") });
        catalog.Register(new("Resilience", "retry", "1.0.0", new(new("Unit"), options),
            new(["options"], "Try the body up to 100 times. Wait between failures. Rethrow the last fault unless exhausted is supplied.", "Resilience v1.0.0"),
            Block: new("Retry", [new("body", "Attempt", true), new("exhausted", "After last failure")], Expand)));
        catalog.Register(new("Resilience", "upperCase", "1.0.0", new(new("String"), new Shape("String")),
            new(["value"], "Convert text to invariant uppercase.", "Resilience v1.0.0"),
            Function: args => JsonValue.Create(args[0]!.GetValue<string>().ToUpperInvariant())));
    }

    private static Syntax Expand(BlockCall context)
    {
        var at = context.At;
        var options = context.Arguments.Single();
        if (options.Kind != Kind.Record)
            throw new ScriptError(at, "Supply a literal options record.");
        var attempts = options.Parts[Array.IndexOf(options.Keys, "attempts")];
        var delay = options.Parts[Array.IndexOf(options.Keys, "delay")];
        if (attempts.Kind != Kind.Literal || attempts.Value!.GetValue<long>() is < 1 or > 100)
            throw new ScriptError(attempts.At, "Choose 1 to 100 attempts.");
        if (delay.Kind != Kind.Literal)
            throw new ScriptError(delay.At, "Supply a duration literal.");
        var count = context.Local("failures");
        var again = context.Local("again");
        var fault = context.Local("fault");
        Syntax Sequence(params Syntax[] nodes) => new(Kind.Block, at, "", nodes);
        Syntax Read(string name) => new(Kind.Read, at, name);
        Syntax Number(long value) => new(Kind.Literal, at, "Int") { Value = JsonValue.Create(value) };
        Syntax Boolean(bool value) => new(Kind.Literal, at, "Bool") { Value = JsonValue.Create(value) };
        Syntax Variable(string name, Syntax initial) => new(Kind.Bind, at, name, initial) { Keys = ["let"] };
        var last = context.Children.GetValueOrDefault("exhausted") ?? new Syntax(Kind.Throw, at, "", Read(fault));
        var onFailure = Sequence(
            new(Kind.Assign, at, count, new Syntax(Kind.Binary, at, "+", Read(count), Number(1))),
            new(Kind.If, at, "", new Syntax(Kind.Binary, at, ">=", Read(count), attempts), last,
                Sequence(new(Kind.Discard, at, "", new Syntax(Kind.Call, at, "delay", delay)),
                         new(Kind.Assign, at, again, Boolean(true)))));
        return Sequence(Variable(count, Number(0)), Variable(again, Boolean(true)),
            new(Kind.While, at, "", Read(again), Sequence(
                new(Kind.Assign, at, again, Boolean(false)),
                new(Kind.Try, at, fault, context.Children["body"], onFailure))));
    }
}
