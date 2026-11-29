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
    /// held by a literal or an Object expression; Elsa 4's member is a string list. A fixed list of method names is bound
    /// as that list. Elsa 3 read text that is not JSON as one method name, unsplit, so such text converts as a one-name
    /// list. A value Elsa 3 read as no list (no expression, a blank value or a blank script) is left unbound: GET in both.
    /// Elsa 3 routed no request for an empty list, a name with surrounding spaces or the text <c>null</c>, so those are
    /// refused. A computed list is refused on a start endpoint, whose methods Elsa 4 fixes when the workflow is published;
    /// a mid-flow endpoint evaluates it at run time in both, so it is carried.
    /// </summary>
    private static JsonElement? CheckHttpEndpointMethods(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        string? json;
        if (value.ValueKind == JsonValueKind.Array)
            json = value.GetRawText();
        else if (!Elsa3TypedValues.TryGetLiteral(value, out json) && !TryGetObjectExpression(value, out json))
        {
            // No expression (Elsa 3 loading ignores a saved memory reference) or a blank script: Elsa 3 read no list and
            // routed GET, as Elsa 4 does for an unbound list.
            if (!Elsa3TypedValues.IsExpression(value) || IsBlankExpression(value))
                return null;
            if (context.Activity.CustomProperties?.CanStartWorkflow != true)
                return value;
            return Outside("is computed by an expression or variable on a start endpoint; Elsa 4 fixes a start endpoint's methods when the workflow is published, so it needs them as a fixed list");
        }

        // Blank text is no list in Elsa 3 (GET), and Elsa 4 defaults an unbound list to GET.
        if (string.IsNullOrWhiteSpace(json))
            return null;

        return ReadMethodList(json, out var methods) switch
        {
            MethodList.Valid => Elsa3TypedValues.CreateLiteral("List<String>", new JsonArray(methods.Select(method => (JsonNode?)JsonValue.Create(method)).ToArray())),
            MethodList.Empty => Outside("names no HTTP method; Elsa 3 routes no request for an empty list, while Elsa 4 would route GET"),
            MethodList.Padded => Outside("has a method name with surrounding spaces, which Elsa 3 never matched to a request; Elsa 4 would route the trimmed name"),
            MethodList.NotAMethod => Outside("has a method name that is not a single HTTP method, such as a comma-separated list, which Elsa 3 never matched to a request"),
            MethodList.NullText => Outside("is the text null, which Elsa 3 read as a method named 'null' that no request uses"),
            _ => Outside("must be a JSON array of HTTP method names, such as [\"POST\"]")
        };

        JsonElement? Outside(string reason)
        {
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {reason}.", EndpointMethodsGuidance, propertyName);
            return null;
        }
    }

    /// <summary>An RFC 9110 token character: a method name is one token, so a comma, space or quote never occurs in one.</summary>
    private static bool IsMethodTokenChar(char c) => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c);

    private enum MethodList { Valid, NotAList, Empty, Padded, NullText, NotAMethod }

    /// <summary>
    /// Reads a JSON array of method names, or text Elsa 3 read as one name, upper-cased and deduplicated as Elsa 4 lists
    /// them. Blank names are dropped: Elsa 3 never matched them, and Elsa 4 skips them.
    /// </summary>
    private static MethodList ReadMethodList(string json, out IReadOnlyList<string> methods)
    {
        methods = [];
        // Elsa 3 parsed JSON only for text whose first non-space character is '[' or '{'; any other text is one method
        // name, unsplit.
        if (json.TrimStart()[0] is not ('[' or '{'))
        {
            if (json == "null")
                return MethodList.NullText;
            json = JsonSerializer.Serialize(new[] { json });
        }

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
            if (!name.All(IsMethodTokenChar))
                return MethodList.NotAMethod;
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                names.Add(name.ToUpperInvariant());
        }

        methods = names;
        return names.Count > 0 ? MethodList.Valid : MethodList.Empty;
    }
}
