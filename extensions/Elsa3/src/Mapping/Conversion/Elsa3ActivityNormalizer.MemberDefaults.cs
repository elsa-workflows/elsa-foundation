using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.ActivityMap.Rewrites;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    /// <summary>The declared type of a converted status list: a list of Int32, the Elsa 4 member's element.</summary>
    private const string StatusListAlias = "List<Int32>";

    private const string StatusListGuidance = "Set a nonempty ExpectedStatusCodes list in Elsa 3 and review its Done/status connections before converting. If every response should continue on one path, list the codes the endpoint returns and connect them all to that path.";

    private static bool HasSourceCorrections(Elsa3MemberRule rule) =>
        rule.OnAbsent is not null || rule.OnBlank is not null || rule.OnLiteralNull is not null ||
        rule.Contract is Elsa3ValueContract.HttpRequestContent;

    private static bool HasPotentialValue(Elsa3RewriteContext context, string member) =>
        context.Activity.AdditionalProperties.Any(p => StringComparer.OrdinalIgnoreCase.Equals(p.Key, member) &&
            p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) &&
            !IsDefaultedInput(p.Value) && !IsLiteralNullInput(p.Value));

    // These are the null wrapped-Input paths in the tagged loader, not arbitrary unbound values.
    private static bool IsDefaultedInput(JsonElement source)
    {
        if (source.ValueKind != JsonValueKind.Object || source.EnumerateObject().Any(p => p.Name is not ("typeName" or "expression")))
            return false;
        if (source.TryGetProperty("typeName", out var type) && (type.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(type.GetString())))
            return false;
        if (!source.TryGetProperty("expression", out var expression))
            return true;
        return source.TryGetProperty("typeName", out _) && expression.ValueKind == JsonValueKind.Object && !expression.EnumerateObject().Any();
    }

    private static bool IsLiteralNullInput(JsonElement source) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty("typeName", out var declared) && declared.ValueKind == JsonValueKind.String &&
        source.TryGetProperty("expression", out var expression) &&
        expression.ValueKind == JsonValueKind.Object && expression.TryGetProperty("type", out var type) &&
        type.ValueKind == JsonValueKind.String && StringComparer.OrdinalIgnoreCase.Equals(type.GetString(), "Literal") &&
        (!expression.TryGetProperty("value", out var value) || value.ValueKind == JsonValueKind.Null);

    private static bool HasLowerableExpressionShape(JsonElement source)
    {
        if (!source.TryGetProperty("typeName", out var declared) || declared.ValueKind != JsonValueKind.String ||
            !Elsa3TypedValues.TryGetExpression(source, out var syntax, out var value))
            return false;

        // Literal/Object can carry JSON and Variable has its own declaration-ID validation. Other syntaxes need
        // text for the shared lowerer to validate them; a non-string payload must not bypass that validation.
        return value.ValueKind == JsonValueKind.String ||
               syntax.Equals("Literal", StringComparison.OrdinalIgnoreCase) ||
               syntax.Equals("Object", StringComparison.OrdinalIgnoreCase) ||
               syntax.Equals("Variable", StringComparison.OrdinalIgnoreCase);
    }

    private static JsonElement WithoutSerializedInputMemoryReference(JsonElement source)
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty("memoryReference", out _))
            return source;

        // Tagged Input loading derives its reference from the expression descriptor and ignores this serialized
        // property. Preserve the expression's value instead of letting the generic memory path replace it.
        // JsonElement's lookup uses the last duplicate property, as the legacy loader does. JsonNode would throw
        // while materializing such an object; retain those lookup semantics while dropping the ignored field.
        var input = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in source.EnumerateObject())
            if (!property.NameEquals("memoryReference"))
                input[property.Name] = property.Value;
        return JsonSerializer.SerializeToElement(input, options: Elsa.Serialization.Core.JsonBaseline.Options);
    }

    private static bool ApplySourceCorrection(Elsa3RewriteContext context, Elsa3MemberRule rule, string property,
        JsonElement source, Dictionary<string, JsonElement> result, Dictionary<string, string> boundBy)
    {
        if (source.ValueKind == JsonValueKind.Null)
            return false; // The delivered bare-JSON-null table remains authoritative.
        if (IsDefaultedInput(source))
        {
            if (rule.OnAbsent is { } absent)
                ApplyNull(context, rule, absent, property, result, boundBy, "a defaulted empty input");
            return true;
        }
        if (rule.Contract == Elsa3ValueContract.NonemptyHttpStatusCodes && RefuseMisspelledStatusSyntax(context, property, source))
            return true;
        if (IsLiteralNullInput(source))
        {
            if ((rule.OnLiteralNull ?? rule.OnNull) is { } literalNull)
                ApplyNull(context, rule, literalNull, property, result, boundBy);
            else
                ApplyRule(context, rule, property, JsonNull, result, boundBy);
            return true;
        }
        // #6306: Elsa 3 reads a Json-typed status list (raw array or text) with its Object handler; the status contract decides
        // it. Without a typeName Elsa 3's input converter yields no input (default [200]), so that shape keeps this refusal.
        if (source.ValueKind == JsonValueKind.Object && !HasLowerableExpressionShape(source) &&
            !(rule.Contract == Elsa3ValueContract.NonemptyHttpStatusCodes && source.TryGetProperty("typeName", out _) &&
              Elsa3TypedValues.TryGetExpression(source, out var sourceSyntax, out _) && sourceSyntax == "Json"))
        {
            context.Error(ValueOutsideContract, $"Member '{property}' has unsupported input/expression metadata; a serialized memory reference alone is not an Elsa 3 input expression.",
                $"Set a compatible expression for '{property}' in Elsa 3; use a Variable expression naming its declaration id for a variable read.", property);
            return true;
        }
        if (rule.OnBlank is { } blank && Elsa3TypedValues.TryGetLiteral(source, out var text) && string.IsNullOrWhiteSpace(text))
        {
            ApplyNull(context, rule, blank, property, result, boundBy, "blank");
            return true;
        }
        if (rule.Rule == Elsa3MemberRuleKind.DefaultFlip && !Elsa3TypedValues.IsBound(source))
        {
            context.Error(ValueOutsideContract, $"Member '{property}' contains an authored value whose legacy conversion is not established; it must not acquire the declared default.",
                $"Set an explicit compatible value for '{property}' in the Elsa 3 workflow.", property);
            return true;
        }
        return false;
    }

    // Run before IsBound: [], "null", and invalid literals are authored values, not defaults.
    private static bool CheckFocusedContract(Elsa3RewriteContext context, Elsa3MemberRule rule, string property,
        JsonElement value, out JsonElement? fitted)
    {
        fitted = value;
        if (value.ValueKind == JsonValueKind.Null)
            return false;
        var literal = Elsa3TypedValues.TryGetLiteral(value, out var text);
        switch (rule.Contract)
        {
            case Elsa3ValueContract.NonemptyHttpStatusCodes:
                if (RefuseMisspelledStatusSyntax(context, property, value))
                    fitted = null;
                else if (TryNonemptyStatusList(value) is { } codes)
                    fitted = Elsa3TypedValues.CreateLiteral(StatusListAlias, new JsonArray(codes.Select(code => (JsonNode?)JsonValue.Create(code)).ToArray()));
                else
                    fitted = Outside("is not a nonempty list of integer status codes in a 'Literal' (numbers) or 'Object' (numbers or quoted integers) value, " +
                        "so the conversion cannot reproduce the codes Elsa 3 routed on; Elsa 4 routes on a fixed list of codes",
                        StatusListGuidance);
                return true;
            case Elsa3ValueContract.PositiveLiteralTimeSpan:
                if (literal && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var interval) && interval > TimeSpan.Zero)
                    fitted = Elsa3TypedValues.CreateLiteral("String", interval.ToString("c", CultureInfo.InvariantCulture));
                else
                    fitted = Outside("must be a positive literal interval; null, blank, invalid and nonpositive legacy values must not become one minute",
                        "Set Interval to a positive literal time span such as 00:05:00 in the Elsa 3 workflow.");
                return true;
            case Elsa3ValueContract.PositiveHttpResponseStatus:
                if (literal && Enum.TryParse<HttpStatusCode>(text, true, out var status) && (int)status > 0)
                    fitted = Elsa3TypedValues.CreateLiteral("Int32", ((int)status).ToString(CultureInfo.InvariantCulture));
                else
                    fitted = Outside("must be a positive literal HTTP status: Elsa 3 assigns the raw status, while Elsa 4 replaces values below one with 200; a computed range is not proven by its declared type",
                        "Set StatusCode to an explicit compatible positive status in the Elsa 3 workflow.");
                return true;
            case Elsa3ValueContract.HttpRequestContent:
                if (literal && text == string.Empty && HasNonNullContentType(context))
                    fitted = Outside("is empty String content: Elsa 3 attaches an empty body and content type, while Elsa 4 omits the body and its headers",
                        "Remove the empty Content or supply nonempty text in the Elsa 3 workflow, and review the receiving endpoint.");
                else if (!literal && value.ValueKind != JsonValueKind.Null)
                    fitted = Outside("must be literal String content whose body presence is known; a computed or referenced String may be empty, in which case Elsa 4 omits the body and its headers",
                        "Set Content to compatible nonempty literal text in the Elsa 3 workflow, or rebuild and review the HTTP request in Elsa 4.");
                return true;
            default:
                return false;
        }

        JsonElement? Outside(string reason, string guidance)
        {
            context.Error(ValueOutsideContract, $"Input '{property}' {reason}.", guidance, property);
            return null;
        }
    }

    private static bool HasNonNullContentType(Elsa3RewriteContext context) =>
        context.Activity.AdditionalProperties.Any(p => StringComparer.OrdinalIgnoreCase.Equals(p.Key, "ContentType") &&
            p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) &&
            !IsDefaultedInput(p.Value) && !IsLiteralNullInput(p.Value));

    /// <summary>
    /// #6306: Elsa 3 matches expression types case-sensitively, so a status list whose type is <c>literal</c> or
    /// <c>object</c> deserialized to no input and ran with the default <c>[200]</c>, whatever value it holds (blank and
    /// null included). Refused, reporting that, rather than read as the authored codes.
    /// </summary>
    private static bool RefuseMisspelledStatusSyntax(Elsa3RewriteContext context, string property, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("expression", out var expression) ||
            expression.ValueKind != JsonValueKind.Object || !expression.TryGetProperty("type", out var typeElement) ||
            typeElement.ValueKind != JsonValueKind.String || typeElement.GetString() is not { } syntax ||
            syntax is "Literal" or "Object" or "Json" ||
            !(syntax.Equals("Literal", StringComparison.OrdinalIgnoreCase) || syntax.Equals("Object", StringComparison.OrdinalIgnoreCase) ||
              syntax.Equals("Json", StringComparison.OrdinalIgnoreCase)))
            return false;

        context.Error(ValueOutsideContract,
            $"Input '{property}' has expression type '{syntax}', which Elsa 3 does not recognise because its expression types are case-sensitive, so Elsa 3 ran the default [200].",
            "Spell the expression type as Elsa 3 does ('Literal' or 'Object') in the Elsa 3 workflow, and check which status codes the workflow should route on, before converting.",
            property);
        return true;
    }

    /// <summary>
    /// #6306: the distinct codes of a nonempty status list as Elsa 3.6 evaluated it, or null when it holds none or only an
    /// expression decides it. A literal holds JSON numbers (Elsa 3's default converter reads no quoted integers); an
    /// <c>Object</c> value (or the obsolete <c>Json</c> type, the same Elsa 3 handler; expression types are matched case-sensitively, as
    /// Elsa 3's descriptor registry does) is read with Elsa 3's <c>IntegerJsonConverter</c>, which also parses quoted integers, as its
    /// Studio stores them (<c>["200","201"]</c>). The declared type (<c>Int32[]</c>, <c>List&lt;Int32&gt;</c>) does not
    /// matter: Elsa 3 converts to the member's <c>ICollection&lt;int&gt;</c>. Each code names one outcome, so the list
    /// is stored canonically as <see cref="StatusListAlias"/> numbers.
    /// </summary>
    private static int[]? TryNonemptyStatusList(JsonElement value)
    {
        string? text;
        bool quotedItems;
        // A bare value (no typed wrapper): Elsa 3 converted its text with the default converter, so numbers only.
        if (value.ValueKind == JsonValueKind.Array)
            (text, quotedItems) = (value.GetRawText(), false);
        else if (value.ValueKind != JsonValueKind.Object && Elsa3TypedValues.TryGetLiteral(value, out var bare))
            (text, quotedItems) = (bare, false);
        else if (Elsa3TypedValues.TryGetExpression(value, out var type, out var expression) && type is "Literal" or "Object" or "Json")
            (text, quotedItems) = (expression.ValueKind == JsonValueKind.String ? expression.GetString() : expression.GetRawText(), type != "Literal");
        else
            return null;

        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() == 0)
                return null;
            var codes = new List<int>();
            foreach (var item in json.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number))
                    codes.Add(number);
                else if (quotedItems && item.ValueKind == JsonValueKind.String &&
                         int.TryParse(item.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    codes.Add(parsed);
                else
                    return null;
            }
            return codes.Distinct().ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
