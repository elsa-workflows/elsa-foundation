using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Mapping.ActivityMap.Rewrites;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    private const string EndpointMethodsGuidance =
        "Select the endpoint's methods as a fixed list in the Elsa 3 workflow, such as [\"POST\"], or remove the binding and pick the methods on the converted Elsa 4 endpoint.";

    /// <summary>
    /// An HttpEndpoint's supported methods (#6310). Elsa 3 saved the list as <c>String[]</c> or <c>List&lt;String&gt;</c>,
    /// held by a literal or an Object expression; Elsa 4's member is a string list it fixes when the workflow is
    /// published. A fixed list of method names is bound as that list. A value Elsa 3 read as no list (no expression, a
    /// blank or null) is left unbound: GET in both. An empty list is refused, because Elsa 3 indexed no route for it
    /// while Elsa 4 would route GET, and so is a name with surrounding spaces, which Elsa 3 never matched. A computed
    /// list has no value at publish and is refused.
    /// </summary>
    private static JsonElement? CheckHttpEndpointMethods(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        string? json;
        if (value.ValueKind == JsonValueKind.Array)
            json = value.GetRawText();
        else if (!Elsa3TypedValues.TryGetLiteral(value, out json) && !TryGetObjectExpression(value, out json))
        {
            if (Elsa3TypedValues.IsExpression(value) || Elsa3TypedValues.IsCaptured(value))
                return Outside("is computed by an expression or variable; Elsa 4 fixes an endpoint's methods when the workflow is published, so it needs them as a fixed list");
            // No expression: Elsa 3 read no list and routed GET, as Elsa 4 does for an unbound list.
            return null;
        }

        // A blank or null list is GET in both: Elsa 3 falls back to GET, and Elsa 4 defaults an unbound list to GET.
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "null")
            return null;

        return ReadMethodList(json, out var methods) switch
        {
            MethodList.Valid => Elsa3TypedValues.CreateLiteral("List<String>", new JsonArray(methods.Select(method => (JsonNode?)JsonValue.Create(method)).ToArray())),
            MethodList.Empty => Outside("names no HTTP method; Elsa 3 routes no request for an empty list, while Elsa 4 would route GET"),
            MethodList.Padded => Outside("has a method name with surrounding spaces, which Elsa 3 never matched to a request; Elsa 4 would route the trimmed name"),
            _ => Outside("must be a JSON array of HTTP method names, such as [\"POST\"]")
        };

        JsonElement? Outside(string reason)
        {
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {reason}.", EndpointMethodsGuidance, propertyName);
            return null;
        }
    }

    private enum MethodList { Valid, NotAList, Empty, Padded }

    /// <summary>
    /// Reads a JSON array of method names, upper-cased and deduplicated as Elsa 4 lists them. Blank names are dropped:
    /// Elsa 3 never matched them, and Elsa 4 skips them.
    /// </summary>
    private static MethodList ReadMethodList(string json, out IReadOnlyList<string> methods)
    {
        methods = [];
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return MethodList.NotAList;
        }

        if (node is not JsonArray array)
            return MethodList.NotAList;

        var names = new List<string>();
        foreach (var item in array)
        {
            if (item is not JsonValue element || element.GetValueKind() != JsonValueKind.String)
                return MethodList.NotAList;
            var name = element.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (name.Trim().Length != name.Length)
                return MethodList.Padded;
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                names.Add(name.ToUpperInvariant());
        }

        methods = names;
        return names.Count > 0 ? MethodList.Valid : MethodList.Empty;
    }
}
