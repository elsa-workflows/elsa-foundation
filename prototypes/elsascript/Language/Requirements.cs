using System.Text.Json;
using System.Text.Json.Nodes;

namespace ElsaScript;

/// <summary>File-wide declarations. Reading these never loads code, reads secrets or contacts a feed.</summary>
public sealed record ScriptRequirements(Dictionary<string,string> Packages, Dictionary<string,JsonObject> Features, int BodyOffset)
{
    public IReadOnlyDictionary<string,Location> Locations { get; init; } = new Dictionary<string,Location>();
    public static ScriptRequirements Read(string source) => new Parser(source).ReadHeader();
    public bool IsEmpty => Packages.Count == 0 && Features.Count == 0;
}

internal sealed partial class Parser
{
    internal ScriptRequirements ReadHeader()
    {
        Dictionary<string,Location> locations = new(StringComparer.Ordinal);
        Dictionary<string,string> packages = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string,JsonObject> features = new(StringComparer.OrdinalIgnoreCase);
        while (Here.Text == "@" && tokens[index + 1].Text is "package" or "feature")
        {
            var at = Take().At;
            var kind = Take().Text;
            Need("(");
            var name = Quoted();
            locations[kind + ":" + name] = at;
            if (kind == "package")
            {
                Need(",");
                if (!packages.TryAdd(name, Quoted())) throw new ScriptError(at, $"Duplicate package '{name}'.");
            }
            else
            {
                var settings = new JsonObject();
                if (Eat(","))
                {
                    Need("{");
                    Items("}", () =>
                    {
                        var key = Name();
                        if (settings.Any(p => string.Equals(key, p.Key, StringComparison.OrdinalIgnoreCase)))
                            throw Error($"Duplicate feature setting '{key}'.");
                        Need(":");
                        settings.Add(key, Setting());
                        return key;
                    });
                }
                if (!features.TryAdd(name, settings)) throw new ScriptError(at, $"Duplicate feature '{name}'.");
            }
            Need(")");
            Eat(";");
        }
        return new(packages, features, packages.Count + features.Count == 0 ? 0 : Here.Offset) { Locations = locations };
    }

    private string Quoted()
    {
        var token = Take();
        if (token.Text.StartsWith('"'))
        {
            try
            {
                var value = JsonSerializer.Deserialize<string>(token.Text);
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            catch (JsonException) { }
        }
        throw new ScriptError(token.At, "Expected a non-empty quoted string.");
    }

    private JsonNode Setting()
    {
        if (Here.Text.StartsWith('"')) return JsonValue.Create(Quoted())!;
        if (Here.Text is "true" or "false") return JsonValue.Create(Take().Text == "true");
        if (Here.Text is "env" or "secret")
        {
            var reference = "$" + Take().Text;
            Need("(");
            var key = Quoted();
            Need(")");
            return new JsonObject { [reference] = key };
        }
        var negative = Eat("-");
        if (!char.IsAsciiDigit(Here.Text[0])) throw Error("Use a string, integer, boolean, env() or secret() for a feature setting.");
        var number = Lexer.Number(Take());
        if (number.IsDuration) throw Error("Use an integer for a feature setting.");
        return JsonValue.Create(negative ? -number.Value : number.Value);
    }
}
