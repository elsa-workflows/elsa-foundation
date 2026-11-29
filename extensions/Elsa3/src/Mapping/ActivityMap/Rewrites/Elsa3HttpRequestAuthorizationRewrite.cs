using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Mapping.Conversion;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// Spec 1250 FR-004 … FR-007: Send HTTP Request's <c>Authorization</c>. Elsa 3.6.3 (<c>SendHttpRequestBase.PrepareRequest</c>)
/// set it as the <c>Authorization</c> header when it was not null or white space, and added the request headers after it.
/// Elsa 4 removed the input (credentials belong to an http connection), but its request headers are sent without
/// validation, so an <c>Authorization</c> entry there sends what Elsa 3 sent. A value computed at run time (JavaScript, or a
/// workflow variable that can hold text) is folded into <c>RequestHeaders</c> as one JavaScript expression, with a warning
/// to move the credential to a connection. A credential written into the definition (a literal, or a static Object value)
/// is refused rather than carried forward, as are sources the fold cannot compose (Liquid).
/// </summary>
internal sealed class Elsa3HttpRequestAuthorizationRewrite : IElsa3NodeRewrite
{
    private const string AuthorizationMember = "Authorization";
    private const string ValidationMember = "DisableAuthorizationHeaderValidation";
    private const string HeadersKey = "RequestHeaders";

    private const string ConnectionGuidance =
        "Create an http connection for this endpoint, bind it to the converted node's Connection, and clear Authorization before converting.";

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.HttpRequestAuthorization;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        if (!context.TryGetProperty(AuthorizationMember, out var property, out var authorization) || IsUnset(authorization))
            return ValueTask.CompletedTask;

        if (Elsa3TypedValues.TryGetLiteral(authorization, out var literal))
        {
            if (string.IsNullOrWhiteSpace(literal))
                return ValueTask.CompletedTask; // Elsa 3 added no header for a blank value.
            context.Error(HttpAuthorizationLiteral,
                $"Input '{property}' holds a literal credential. Elsa 3 sent it as the Authorization header; Elsa 4 has no Authorization input, and a credential written into the definition is not carried forward.",
                ConnectionGuidance, property);
            return ValueTask.CompletedTask;
        }

        if (!TryAuthorizationScript(context, authorization, out var authorizationSource, out var reason))
        {
            context.Error(ValueOutsideContract,
                $"Input '{property}' {reason}, so the conversion cannot send it as the Authorization header as Elsa 3 did.",
                ConnectionGuidance + " Or compute the value in a JavaScript expression, or read a String variable, before converting.",
                property);
            return ValueTask.CompletedTask;
        }

        if (!TryHeadersSource(context, out var headersSource, out var headersReason))
        {
            context.Error(ValueOutsideContract,
                $"Input '{property}' must be sent next to the request headers, but RequestHeaders {headersReason}, so the conversion cannot combine them.",
                "Compute RequestHeaders in a JavaScript expression (or write them as a literal map) before converting, or move the credential to an http connection.",
                property);
            return ValueTask.CompletedTask;
        }

        context.SetProperty(HeadersKey, Elsa3TypedValues.CreateExpression("HttpHeaders", "JavaScript", FoldedHeaders(headersSource, authorizationSource)));
        context.Warning(HttpAuthorizationUseConnection,
            $"Input '{property}' is sent as the Authorization request header, computed as in Elsa 3 and kept in workflow state. Elsa 4 keeps credentials on an http connection.",
            "Create an http connection for this endpoint, bind it to the converted node's Connection, and remove the Authorization entry from RequestHeaders.",
            property);
        if (!ValidationDisabled(context))
            context.Warning(AuthHeaderUnvalidated,
                $"Elsa 3 validated input '{property}' as an Authorization header and faulted on an invalid value; Elsa 4 sends the value as it is.",
                "No action is needed for a valid value such as 'Bearer <token>'.",
                property);
        return ValueTask.CompletedTask;
    }

    private static bool IsUnset(JsonElement value) =>
        value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || Elsa3TypedValues.IsNullLiteral(value) || !Elsa3TypedValues.IsBound(value);

    /// <summary>The authorization value as a JavaScript function body: a script's own body, or a read of the variable it names.</summary>
    private static bool TryAuthorizationScript(Elsa3RewriteContext context, JsonElement value, out string body, out string reason)
    {
        body = string.Empty;
        reason = string.Empty;
        if (!Elsa3TypedValues.TryGetExpression(value, out var syntax, out var expression))
        {
            reason = "has a shape the converter does not recognise";
            return false;
        }

        if (string.Equals(syntax, "JavaScript", StringComparison.OrdinalIgnoreCase))
        {
            if (expression.ValueKind != JsonValueKind.String)
            {
                reason = "is JavaScript whose source is not text";
                return false;
            }

            if (!Elsa3JavaScriptBodies.TryReturningBody(expression.GetString() ?? string.Empty, out var scriptBody, out var bodyReason))
            {
                reason = $"is a JavaScript expression that {bodyReason}";
                return false;
            }

            body = scriptBody!;
            return true;
        }

        if (string.Equals(syntax, "Variable", StringComparison.OrdinalIgnoreCase))
        {
            // Elsa 3 stores a variable read as the declaration id, or as an object { id, name }.
            var id = expression.ValueKind switch
            {
                JsonValueKind.String => expression.GetString(),
                JsonValueKind.Object when expression.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String => idElement.GetString(),
                _ => null
            };
            var variable = context.Plan.WorkflowVariables.Keys.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Id, id));
            if (variable is null)
            {
                reason = "reads a variable that is not a workflow variable the conversion can name";
                return false;
            }

            if (variable.IsArray || !CanHoldText(variable.TypeName))
            {
                reason = $"reads variable '{variable.Name}', whose type '{variable.TypeName}' cannot hold the header's text";
                return false;
            }

            body = $"return getVariable({JsonSerializer.Serialize(variable.Name)});";
            return true;
        }

        reason = string.Equals(syntax, "Object", StringComparison.OrdinalIgnoreCase)
            ? "is a static Object value, a credential written into the definition"
            : $"is a '{syntax}' expression, and only JavaScript or a variable read is combined with the request headers";
        return false;
    }

    /// <summary>A String variable, or an untyped one (Elsa 3's <c>Object</c>), can hold the header text Elsa 3 sent.</summary>
    private static bool CanHoldText(string? typeName)
    {
        var simple = typeName?.Split(',', 2)[0].Trim() ?? string.Empty;
        simple = simple[(simple.LastIndexOf('.') + 1)..];
        return simple.Length == 0 || simple.Equals("String", StringComparison.OrdinalIgnoreCase) || simple.Equals("Object", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The converted request headers as a JavaScript expression: none, a JSON map, or a script call.</summary>
    private static bool TryHeadersSource(Elsa3RewriteContext context, out string source, out string reason)
    {
        source = "{}";
        reason = string.Empty;
        if (!context.Activity.AdditionalProperties.TryGetValue(HeadersKey, out var headers) || IsUnset(headers))
            return true;

        if (Elsa3ActivityNormalizer.TryGetObjectExpression(headers, out var json) || Elsa3TypedValues.TryGetLiteral(headers, out json))
        {
            try
            {
                if (JsonNode.Parse(json ?? "{}") is JsonObject map)
                {
                    source = map.ToJsonString();
                    return true;
                }
            }
            catch (JsonException)
            {
            }

            reason = "is not a JSON object of header values";
            return false;
        }

        if (Elsa3TypedValues.TryGetExpression(headers, out var syntax, out var expression) &&
            string.Equals(syntax, "JavaScript", StringComparison.OrdinalIgnoreCase) && expression.ValueKind == JsonValueKind.String)
        {
            if (!Elsa3JavaScriptBodies.TryReturningBody(expression.GetString() ?? string.Empty, out var body, out var bodyReason))
            {
                reason = $"is a JavaScript expression that {bodyReason}";
                return false;
            }

            source = "(() => {\n" + body + "\n  })()";
            return true;
        }

        reason = $"is a '{syntax}' expression, and only JavaScript or a literal map is combined with the authorization";
        return false;
    }

    /// <summary>
    /// One JavaScript expression returning the authored headers plus <c>Authorization</c> when Elsa 3 would have sent it (not
    /// null, undefined or white space), as text, replacing any header of that name. Each source sits on its own lines, so
    /// none can reach into the wrapper; helper names carry a <c>$elsa3</c> prefix no Elsa 3 script plausibly uses.
    /// </summary>
    internal static string FoldedHeaders(string headersSource, string authorizationBody) =>
        new StringBuilder("(() => {\n  const $elsa3Authorization = (() => {\n")
            .Append(authorizationBody)
            .Append("\n  })();\n  const $elsa3Headers = ")
            .Append(headersSource)
            .Append(";\n  const $elsa3RequestHeaders = Object.assign({}, $elsa3Headers);\n")
            .Append("  if ($elsa3Authorization !== undefined && $elsa3Authorization !== null && String($elsa3Authorization).trim() !== '') {\n")
            .Append("    for (const $elsa3Name of Object.keys($elsa3RequestHeaders)) {\n")
            .Append("      if ($elsa3Name.toLowerCase() === 'authorization') delete $elsa3RequestHeaders[$elsa3Name];\n")
            .Append("    }\n")
            .Append("    $elsa3RequestHeaders['Authorization'] = String($elsa3Authorization);\n")
            .Append("  }\n  return $elsa3RequestHeaders;\n})()")
            .ToString();

    /// <summary>Whether <c>DisableAuthorizationHeaderValidation</c> is the literal <c>true</c>; Elsa 3 validated otherwise.</summary>
    private static bool ValidationDisabled(Elsa3RewriteContext context) =>
        context.TryGetProperty(ValidationMember, out _, out var value) &&
        Elsa3TypedValues.TryGetLiteral(value, out var literal) &&
        bool.TryParse(literal?.Trim(), out var disabled) && disabled;
}
