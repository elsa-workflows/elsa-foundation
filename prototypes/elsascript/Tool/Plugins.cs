using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CShells.Features;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;

namespace ElsaScript.Cli;

// Select only package features by public name. CShells owns activation and dependency ordering.
internal sealed record Plugins(IScriptModule[] Modules, Type[] Extensions, LocalFeature[] Features, HashSet<string> ActivityTypes)
{
    public static Plugins Bind(Type[] types, Manifest manifest)
    {
        var offered = types.Where(t => typeof(IShellFeature).IsAssignableFrom(t))
            .Select(t => (Type: t, Attribute: t.GetCustomAttribute<ShellFeatureAttribute>()))
            .Where(item => item.Attribute != null).ToArray();
        var features = new List<LocalFeature>();
        foreach (var (name, settings) in manifest.Features)
        {
            var choices = offered.Where(f => f.Attribute!.Name == name).ToArray();
            if (choices.Length != 1)
                throw new InvalidDataException(choices.Length > 1 ? $"Ambiguous feature '{name}'." :
                    $"Unknown feature '{name}'. Available package features: {string.Join(", ", offered.Select(f => f.Attribute!.Name))}.");
            var type = choices[0].Type;
            var options = new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in settings)
            {
                var property = type.GetProperty(key, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
                if (property?.SetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0)
                    throw new InvalidDataException($"Unknown setting '{name}.{key}'.");
                if (!options.TryAdd(property.Name, Resolve(value, property.PropertyType, name + "." + key)))
                    throw new InvalidDataException($"Duplicate setting '{name}.{key}'.");
            }
            features.Add(new(type, options));
        }

        // Registration is still required. Never opt the rest of the host's built-in catalog in.
        var activities = types.Select(t => t.GetCustomAttribute<Elsa.Activities.ActivityAttribute>()?.Type)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        return new(types.Where(t => typeof(IScriptModule).IsAssignableFrom(t)).Select(t => (IScriptModule)Activator.CreateInstance(t)!).ToArray(),
            types.Where(t => typeof(IScriptExtension).IsAssignableFrom(t)).ToArray(), features.ToArray(), activities);
    }

    private static object Resolve(JsonNode? value, Type type, string key)
    {
        string? text;
        if (value is JsonObject reference && reference.Count == 1 && reference.First().Key is "$env" or "$secret")
        {
            var pair = reference.First();
            var name = pair.Value?.GetValue<string>() ?? "";
            if (!Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z")) throw new InvalidDataException($"Invalid reference for '{key}'.");
            var variable = pair.Key == "$secret" ? "ELSASCRIPT_SECRET_" + name : name;
            text = Environment.GetEnvironmentVariable(variable) ?? throw new InvalidDataException($"Set {variable} for '{key}'.");
        }
        else if (value is JsonValue scalar && scalar.GetValueKind() is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            text = scalar.ToString();
        else throw new InvalidDataException($"Expected a scalar or reference for '{key}'.");
        if (type == typeof(string)) return text;
        if (type == typeof(bool) && bool.TryParse(text, out var flag)) return flag;
        if (type == typeof(long) && long.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var number)) return number;
        if (type == typeof(int) && int.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var integer)) return integer;
        throw new InvalidDataException($"Invalid or unsupported setting '{key}'. Expected {type.Name}.");
    }
}
