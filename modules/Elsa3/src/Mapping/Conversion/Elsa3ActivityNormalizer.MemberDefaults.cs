using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    /// <summary>The declared type of a converted status list: a list of Int32, the Elsa 4 member's element.</summary>
    private const string StatusListAlias = "List<Int32>";

    private const string StatusListGuidance = "In Elsa 3, give ExpectedStatusCodes at least one status code, such as [200, 404], check the connections that leave this activity from Done and from each status code, and run the migration again. When every answer should go the same way, list the codes the endpoint can answer with and connect them all to the same activity.";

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
                ApplyNull(context, rule, absent, property, result, boundBy, "an input without a value");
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
            context.Error(ValueOutsideContract, $"Member '{property}' is not written the way Elsa 3 writes an input, so the conversion cannot read a value from it. An input has a 'typeName' and an 'expression' with a type and a value; a 'memoryReference' alone is not an input.",
                $"In Elsa 3, open the activity in the designer, set '{property}' again (a fixed value, an expression or a variable) and save, then run the migration again. In the definition's JSON an input looks like {{\"typeName\": \"String\", \"expression\": {{\"type\": \"Literal\", \"value\": \"acme\"}}}}; an input that reads a variable has the expression type Variable and, as its value, an object with the variable's id: {{\"type\": \"Variable\", \"value\": {{\"id\": \"<the variable's id>\"}}}}.", property);
            return true;
        }
        if (rule.OnBlank is { } blank && Elsa3TypedValues.TryGetLiteral(source, out var text) && string.IsNullOrWhiteSpace(text))
        {
            ApplyNull(context, rule, blank, property, result, boundBy, "blank");
            return true;
        }
        if (rule.Rule == Elsa3MemberRuleKind.DefaultFlip && !Elsa3TypedValues.IsBound(source))
        {
            context.Error(ValueOutsideContract, $"Member '{property}' holds a value that the conversion cannot read as Elsa 3 read it. Leaving it out would make the activity run with the default of '{property}', which is not what the Elsa 3 workflow says.",
                $"In Elsa 3, give '{property}' the value the activity should run with, written out in full, and run the migration again.", property);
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
                    fitted = Outside("is not a fixed list of status codes that the conversion can read, such as [200, 404]. It does not read an empty list, a list that an expression gives, or a list with an item that is not a status code number. " +
                        "Elsa 4 needs the list fixed, because each status code becomes an outcome of the activity that a connection can leave from",
                        StatusListGuidance);
                return true;
            case Elsa3ValueContract.PositiveLiteralTimeSpan:
                if (literal && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var interval) && interval > TimeSpan.Zero)
                    fitted = Elsa3TypedValues.CreateLiteral("String", interval.ToString("c", CultureInfo.InvariantCulture));
                else
                    fitted = Outside("is not a fixed time span above zero. An empty, invalid, zero or negative value does not convert: the conversion will not replace it with one minute",
                        "In Elsa 3, set Interval to a fixed time span above zero, such as 00:05:00 for five minutes, and run the migration again.");
                return true;
            case Elsa3ValueContract.PositiveHttpResponseStatus:
                if (literal && Enum.TryParse<HttpStatusCode>(text, true, out var status) && (int)status > 0)
                    fitted = Elsa3TypedValues.CreateLiteral("Int32", ((int)status).ToString(CultureInfo.InvariantCulture));
                else
                    fitted = Outside("is not a fixed HTTP status above zero, such as 404 or NotFound. Elsa 3 answered with the status exactly as given, and Elsa 4 answers 200 for a value below one; for a status that an expression gives, the conversion cannot tell which of the two applies",
                        "In Elsa 3, set StatusCode to a fixed status, as a number (404) or a name (NotFound), and run the migration again.");
                return true;
            case Elsa3ValueContract.HttpRequestContent:
                // Literal content (empty included) is carried; without a content type the ContentType rule refuses it,
                // because Elsa 3 sent no body there and Elsa 4 would send the bound Content.
                fitted = literal ? value : CheckHttpRequestContent(context, property, value);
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

    /// <summary>
    /// The string a JavaScript input always gives: its whole source is one string literal, with or without <c>return</c>
    /// and a semicolon, and without an escape or a line break. Null for anything else, a template literal included, and
    /// for a <c>return</c> with the string on the next line, which returns nothing.
    /// </summary>
    private static string? ConstantScriptText(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object || !Elsa3TypedValues.TryGetExpression(input, out var syntax, out var expression) ||
            !StringComparer.Ordinal.Equals(syntax, "JavaScript") || expression.ValueKind != JsonValueKind.String)
            return null;

        var match = ConstantStringScript().Match(expression.GetString()!);
        return match.Success ? match.Groups["text"].Value : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex("""^\s*(?:return[^\S\r\n\u2028\u2029]+)?(?<quote>['"])(?<text>[^'"\\\r\n]*)\k<quote>\s*;?\s*$""", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ConstantStringScript();

    /// <summary>Media types Elsa 3.6.3's text writer handles (<c>TextContentFactory</c>): a string as is, anything else <c>ToString()</c>.</summary>
    private static readonly string[] Elsa3TextMediaTypes = ["text/plain", "text/richtext", "text/html"];

    /// <summary>Media types Elsa 3.6.3's XML writer handles (<c>XmlContentFactory</c>): a string as is, anything else <c>XmlSerializer</c> output.</summary>
    private static readonly string[] Elsa3XmlMediaTypes = ["application/xml", "text/xml", "application/soap+xml"];

    /// <summary>The Elsa 3.6.3 writer a literal content type selects (<c>SendHttpRequestBase.SelectContentWriter</c>).</summary>
    private enum Elsa3ContentWriter { Json, Text, Xml, Form }

    /// <summary>
    /// Spec 1250 FR-009 … FR-013: computed Send HTTP Request content. Elsa 3 sent a body whenever Content was not null
    /// (empty text included), and Elsa 4 now does too. Elsa 3 stored every Content with the declared type <c>Object</c>
    /// (<c>Input&lt;object?&gt;</c>) and used the evaluated value as it was, so the declaration says nothing about the value;
    /// the content type picked the writer, matched by exact (case-sensitive) media type, with the JSON writer as the fallback.
    /// The JSON, text and XML writers sent a string as is; the JSON writer serialized anything else
    /// (<c>content as string ?? JsonSerializer.Serialize(content)</c>). So a Liquid template (always text), a static Object
    /// value (its authored text, which Elsa 3 did not parse for an <c>object</c> input) and a String variable convert as they
    /// are; a JavaScript value converts for the JSON writer as a script returning the same text, and for the text and XML
    /// writers as a script that sends a string and faults at run time on any other value. The form writer, a computed
    /// content type and a variable that may hold a non-string are refused, each with its own guidance.
    /// </summary>
    private static JsonElement? CheckHttpRequestContent(Elsa3RewriteContext context, string property, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null || !Elsa3TypedValues.TryGetExpression(value, out var syntax, out var expression))
            return value;

        // The content type picked Elsa 3's writer for every computed value, so it is read first.
        var contentType = context.Activity.AdditionalProperties
            .FirstOrDefault(p => StringComparer.OrdinalIgnoreCase.Equals(p.Key, "ContentType")).Value;
        if (contentType.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || IsDefaultedInput(contentType) || IsLiteralNullInput(contentType))
            return value; // The ContentType rule refuses bound Content without a content type.
        var mediaTypeText = ConstantScriptText(contentType);
        if (mediaTypeText is null && !Elsa3TypedValues.TryGetLiteral(contentType, out mediaTypeText))
            return Outside("is computed, and so is its content type; the content type decided whether and how Elsa 3 wrote the value",
                "In Elsa 3, give ContentType a literal media type, and run the migration again. Before: ContentType is the JavaScript 'return getAcmeFormat() == \"xml\" ? \"text/xml\" : \"application/json\";'. " +
                "After: two Send HTTP Request activities behind a Decision on 'getAcmeFormat() == \"xml\"', one with the literal content type text/xml and one with application/json. " +
                "A script that only returns one string ('return \"text/xml\";') already converts as that literal. Check: each request still sends the content type its branch had.");
        if (string.IsNullOrWhiteSpace(mediaTypeText))
            return value; // The ContentType rule refuses a blank content type.

        var writer = Writer(mediaTypeText);
        if (writer == Elsa3ContentWriter.Form)
            return Outside("is computed with a form content type; Elsa 3 built form fields from an object and faulted on text, and Elsa 4 sends text as it is",
                "No change in the Elsa 3 workflow converts a computed form body: Elsa 3 needed an object for it and faulted on text, and Elsa 4 needs the form text ('sku=' + encodeURIComponent(sku) + '&qty=2'). " +
                "Report this finding as a conversion you need, or make the call in a custom activity of your own that an Elsa 4 activity replaces.");

        // A Liquid template renders text, which the JSON, text and XML writers all sent as is. It is declared String, the
        // Elsa 4 member's type, because Elsa 3 stored every Content as Object.
        if (string.Equals(syntax, "Liquid", StringComparison.OrdinalIgnoreCase))
            return expression.ValueKind == JsonValueKind.String
                ? Elsa3TypedValues.CreateExpression("String", "Liquid", expression.GetString()!)
                : Outside("is a Liquid expression whose template is not text", "Set Content to a Liquid template or literal text before converting.");

        // A String variable holds text or null: sent as is, or no body. It is read by a String script, as any variable read.
        if (string.Equals(syntax, "Variable", StringComparison.OrdinalIgnoreCase))
        {
            var variable = ReadVariable(context, expression);
            if (variable is { IsArray: false } && Elsa3TypedValues.SimpleTypeName(variable.TypeName ?? string.Empty).Equals("String", StringComparison.OrdinalIgnoreCase))
                return Elsa3TypedValues.CreateExpression("String", "JavaScript", $"return getVariable({JsonSerializer.Serialize(variable.Name)});");
            return Outside(variable is null
                    ? "reads a variable that is not a workflow variable the conversion can name"
                    : $"reads variable '{variable.Name}' of type '{variable.TypeName}'; Elsa 3 sent a string as is but wrote any other value through the content type's writer, and the conversion cannot tell which the variable holds",
                "Read the variable in a JavaScript expression for Content, for example return getVariable('AcmeOrder');, with a JSON content type, before converting.");
        }

        if (TryGetObjectExpression(value, out var text))
            return string.IsNullOrWhiteSpace(text)
                ? Elsa3TypedValues.CreateLiteral("String", (JsonNode?)null) // Elsa 3 evaluated a blank Object value to null: no body.
                : Elsa3TypedValues.CreateLiteral("String", text!);

        if (!string.Equals(syntax, "JavaScript", StringComparison.OrdinalIgnoreCase) || expression.ValueKind != JsonValueKind.String)
            return Outside($"is a '{syntax}' expression, which the conversion cannot carry as request text",
                "Compute Content in a JavaScript expression, or set it to literal text, before converting.");

        if (!Elsa3JavaScriptBodies.TryReturningBody(expression.GetString() ?? string.Empty, out var body, out var reason))
            return Outside($"is a JavaScript expression that {reason}, so its value cannot be sent as Elsa 3 sent it",
                "End the script with the value to send, or a return statement, before converting.");
        if (writer == Elsa3ContentWriter.Json)
            return Elsa3TypedValues.CreateExpression("String", "JavaScript", JsonContentScript(body!));

        // Spec 1250 FR-011a: the text and XML writers sent a string as is and anything else as .NET text or XML, which
        // Elsa 4 cannot reproduce; a string converts exactly, any other value faults the step at run time.
        context.Warning(HttpContentTextOnly,
            $"Input '{property}' is computed by JavaScript with a text or XML content type. A string is sent as it is and null sends no body, as in Elsa 3; any other value faults the step at run time, where Elsa 3 sent its .NET text or XML (such as an object's type name or True).",
            "No action is needed when the script always returns text. Otherwise return the text the receiver expects.",
            property);
        return Elsa3TypedValues.CreateExpression("String", "JavaScript", TextContentScript(body!, NodeName(context), mediaTypeText.Trim()));

        JsonElement? Outside(string reason, string guidance)
        {
            context.Error(ValueOutsideContract, $"Input '{property}' {reason}.", guidance, property);
            return null;
        }
    }

    /// <summary>
    /// Spec 1250 FR-011a: the content script for Elsa 3's text and XML writers: a string as is, null or undefined as no body,
    /// any other value a run-time fault that names the node, the content type and the value's kind, never the value.
    /// </summary>
    internal static string TextContentScript(string body, string nodeName, string contentType)
    {
        // JavaScript string literals of the message's parts; the serializer escapes any quote or line break.
        var prefix = JsonSerializer.Serialize($"Send HTTP Request '{nodeName}' with content type '{contentType}' computed Content that is ");
        var suffix = JsonSerializer.Serialize(", not text. Elsa 3 sent such a value as its .NET text or XML; return the text to send.");
        return "(() => {\n  const $elsa3Content = (() => {\n" + body + "\n  })();\n" +
               "  if ($elsa3Content === undefined || $elsa3Content === null || typeof $elsa3Content === 'string') return $elsa3Content;\n" +
               "  throw new Error(" + prefix + " + (Array.isArray($elsa3Content) ? 'an array' : 'of type ' + typeof $elsa3Content) + " + suffix + ");\n})()";
    }

    private static string NodeName(Elsa3RewriteContext context) =>
        string.IsNullOrWhiteSpace(context.Activity.Name) ? context.Activity.Id : context.Activity.Name!;

    /// <summary>
    /// Elsa 3.6.3 parsed the content type and matched its media type exactly against each registered writer's list. Its
    /// host registers the text, JSON, XML and form writers only (<c>HttpFeature.cs</c> lines 187-190): the binary writer is
    /// never registered, so <c>application/octet-stream</c>, like any unlisted type, went through the JSON fallback.
    /// </summary>
    private static Elsa3ContentWriter Writer(string mediaTypeText)
    {
        var mediaType = mediaTypeText.Split(';', 2)[0].Trim();
        if (mediaType == "application/x-www-form-urlencoded")
            return Elsa3ContentWriter.Form;
        if (Elsa3TextMediaTypes.Contains(mediaType, StringComparer.Ordinal))
            return Elsa3ContentWriter.Text;
        return Elsa3XmlMediaTypes.Contains(mediaType, StringComparer.Ordinal) ? Elsa3ContentWriter.Xml : Elsa3ContentWriter.Json;
    }

    /// <summary>The workflow variable a Variable expression reads: Elsa 3 stores its declaration id, or an object <c>{ id, name }</c>.</summary>
    internal static Elsa3Variable? ReadVariable(Elsa3RewriteContext context, JsonElement expression)
    {
        var id = expression.ValueKind switch
        {
            JsonValueKind.String => expression.GetString(),
            JsonValueKind.Object when expression.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String => idElement.GetString(),
            _ => null
        };
        return context.Plan.WorkflowVariables.Keys.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Id, id));
    }

    /// <summary>
    /// Spec 1250 FR-011: the content script as a String expression that sends what Elsa 3's JSON writer sent: a string as
    /// is, null or undefined as no body, any other value as its JSON text. The source sits on its own lines, so it cannot
    /// reach into the wrapper; the helper name carries a <c>$elsa3</c> prefix no Elsa 3 script plausibly uses.
    /// </summary>
    internal static string JsonContentScript(string body) =>
        "(() => {\n  const $elsa3Content = (() => {\n" + body + "\n  })();\n" +
        "  return $elsa3Content === undefined || $elsa3Content === null || typeof $elsa3Content === 'string' ? $elsa3Content : JSON.stringify($elsa3Content);\n})()";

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
