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
    /// published. A fixed list of method names is bound as that list. An empty list is refused: Elsa 3 indexed no route
    /// for it, while Elsa 4 would route GET. A computed list has no value at publish and is refused.
    /// </summary>
    private static JsonElement? CheckHttpEndpointMethods(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        if (!Elsa3TypedValues.TryGetLiteral(value, out var json) && !TryGetObjectExpression(value, out json))
            return Outside("is computed by an expression or variable; Elsa 4 fixes an endpoint's methods when the workflow is published, so it needs them as a fixed list");

        // A blank or null list is GET in both: Elsa 3 falls back to GET, and Elsa 4 defaults an unbound list to GET.
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "null")
            return null;

        if (!TryMethodList(json, out var methods))
            return Outside("must be a nonempty JSON array of HTTP method names, such as [\"POST\"]; Elsa 3 routes no request for an empty list, while Elsa 4 would route GET");

        return Elsa3TypedValues.CreateLiteral("List<String>", new JsonArray(methods.Select(method => (JsonNode?)JsonValue.Create(method)).ToArray()));

        JsonElement? Outside(string reason)
        {
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {reason}.", EndpointMethodsGuidance, propertyName);
            return null;
        }
    }

    /// <summary>
    /// The method names of a JSON array of strings, trimmed and upper-cased as Elsa 4 lists them; blank names are
    /// dropped. False when the text is not such an array or names no method.
    /// </summary>
    private static bool TryMethodList(string? json, out IReadOnlyList<string> methods)
    {
        methods = [];
        JsonNode? node;
        try
        {
            node = string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return false;
        }

        if (node is not JsonArray array)
            return false;

        var names = new List<string>();
        foreach (var item in array)
        {
            if (item is not JsonValue element || element.GetValueKind() != JsonValueKind.String)
                return false;
            var name = element.GetValue<string>().Trim();
            if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                names.Add(name.ToUpperInvariant());
        }

        methods = names;
        return names.Count > 0;
    }
}
