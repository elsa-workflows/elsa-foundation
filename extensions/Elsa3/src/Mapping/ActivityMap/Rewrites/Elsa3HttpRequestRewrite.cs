using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Mapping.Conversion;
using Elsa3.Models;
using Microsoft.Extensions.Options;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// What a Send HTTP Request needs beyond its member rules: the Elsa 3 host's time-out (#6341) and the authorization header.
/// </summary>
/// <remarks>
/// <para>Elsa 3 took the time-out from the host's HTTP client, so the export does not hold it. Elsa 4 waits 60 seconds unless
/// the activity says otherwise, so the host's own time-out is written on the activity, and an unknown one is refused.</para>
/// <para>Spec 1250 FR-004 … FR-007: Send HTTP Request's <c>Authorization</c>. Elsa 3.6.3 (<c>SendHttpRequestBase.PrepareRequest</c>)
/// set it as the <c>Authorization</c> header when it was not null or white space, and added the request headers after it.
/// Elsa 4 removed the input (credentials belong to an http connection), but its request headers are sent without
/// validation, so an <c>Authorization</c> entry there sends what Elsa 3 sent. A value computed at run time (JavaScript, or a
/// workflow variable that can hold text) is folded into <c>RequestHeaders</c> as one JavaScript expression, with a warning
/// to move the credential to a connection. A credential written into the definition (a literal, or a static Object value)
/// is refused rather than carried forward, as are sources the fold cannot compose (Liquid).</para>
/// </remarks>
internal sealed class Elsa3HttpRequestRewrite(IOptions<Elsa3ConversionOptions> options) : IElsa3NodeRewrite
{
    private const string AuthorizationMember = "Authorization";
    private const string ValidationMember = "DisableAuthorizationHeaderValidation";
    private const string HeadersKey = "RequestHeaders";
    private const string TimeoutKey = "Timeout";

    private const string ConnectionGuidance =
        "In Elsa 3, clear Authorization on this activity and run the migration again. Then, in Elsa 4, create an http connection that holds the credential for this endpoint and select it in the Connection input of the converted activity. Until that is done, the request goes out without the credential.";

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.HttpRequest;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        SetTimeout(context);
        SetAuthorization(context);
        return ValueTask.CompletedTask;
    }

    private void SetTimeout(Elsa3RewriteContext context)
    {
        if (options.Value.SourceHttpTimeout is { } timeout)
            context.SetProperty(TimeoutKey, Elsa3TypedValues.CreateLiteral("TimeSpan", timeout.ToString("c", CultureInfo.InvariantCulture)));
        else
            context.Error(HttpTimeoutUnknown,
                "The conversion does not know how long the Elsa 3 server waited for the answer to this request: the server's HTTP client decided that, and the export does not hold it. Elsa 4 waits 60 seconds, so a slower answer could make the workflow go on from Timeout where it went on from Done in Elsa 3.",
                "Find the timeout of the Elsa 3 server's HTTP client. It is 100 seconds, .NET's default, unless the server's own code or configuration sets another. Give it to the converter and run the migration again: " +
                "with the migration CLI, add '--source-http-timeout 00:01:40'; in a host, set SourceHttpTimeout of the feature Elsa3Mapping to '00:01:40'.");
    }

    private static void SetAuthorization(Elsa3RewriteContext context)
    {
        if (!context.TryGetProperty(AuthorizationMember, out var property, out var authorization) || IsUnset(authorization))
            return;

        if (Elsa3TypedValues.TryGetLiteral(authorization, out var literal))
        {
            if (string.IsNullOrWhiteSpace(literal))
                return; // Elsa 3 added no header for a blank value.
            context.Error(HttpAuthorizationLiteral,
                $"Input '{property}' holds a credential typed into the workflow as fixed text. Elsa 3 sent it as the Authorization header. Elsa 4 has no Authorization input, and the conversion does not copy a credential that is written in the workflow definition.",
                ConnectionGuidance, property);
            return;
        }

        if (!TryAuthorizationScript(context, authorization, out var authorizationSource, out var reason))
        {
            context.Error(ValueOutsideContract,
                $"Input '{property}' {reason}, so the conversion cannot send it as the Authorization header as Elsa 3 did.",
                ConnectionGuidance + " Or, in Elsa 3, compute the Authorization value with a JavaScript expression or read it from a String variable: the conversion then sends it as the Authorization header, as Elsa 3 did.",
                property);
            return;
        }

        if (!TryHeadersSource(context, out var headersSource, out var headersReason))
        {
            context.Error(ValueOutsideContract,
                $"Input '{property}' gives the Authorization header. Elsa 4 has no Authorization input, so the conversion adds that header to RequestHeaders. It cannot do that here, because RequestHeaders {headersReason}.",
                "In Elsa 3, make RequestHeaders a JavaScript expression or a fixed JSON map of header names and values, without an Authorization entry of its own, and run the migration again. " +
                "Example of a fixed map: '{ \"X-Acme-Tenant\": \"acme-north\" }'. " +
                "Or clear Authorization in Elsa 3 and keep the credential on an http connection in Elsa 4.",
                property);
            return;
        }

        context.SetProperty(HeadersKey, Elsa3TypedValues.CreateExpression("HttpHeaders", "JavaScript", FoldedHeaders(headersSource, authorizationSource)));
        context.Warning(HttpAuthorizationUseConnection,
            $"Input '{property}' is sent as the Authorization request header, computed as in Elsa 3 and kept in workflow state. Elsa 4 keeps credentials on an http connection.",
            "The request works as converted. To keep the credential out of the workflow: in Elsa 4, create an http connection that holds the credential for this endpoint, select it in the Connection input of the converted activity, and remove the Authorization entry from its RequestHeaders.",
            property);
        if (!ValidationDisabled(context))
            context.Warning(AuthHeaderUnvalidated,
                $"Elsa 3 validated input '{property}' as an Authorization header and faulted on an invalid value; Elsa 4 sends the value as it is.",
                "No action is needed for a valid value such as 'Bearer <token>'.",
                property);
    }

    // A blank script or template evaluated to null or white space in Elsa 3, which added no header.
    // A Literal without a value is null, whatever serialized memory reference rides along (Elsa 3 ignores it on an input).
    private static bool IsUnset(JsonElement value) =>
        value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || Elsa3TypedValues.IsNullLiteral(value) || !Elsa3TypedValues.IsBound(value) ||
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty("expression", out var literal) && literal.ValueKind == JsonValueKind.Object &&
        literal.TryGetProperty("type", out var literalType) && literalType.ValueKind == JsonValueKind.String && literalType.GetString() == "Literal" &&
        (!literal.TryGetProperty("value", out var literalValue) || literalValue.ValueKind == JsonValueKind.Null) ||
        Elsa3TypedValues.IsExpression(value) && Elsa3TypedValues.TryGetExpression(value, out _, out var source) &&
        source.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(source.GetString());

    /// <summary>The authorization value as a JavaScript function body: a script's own body, or a read of the variable it names.</summary>
    private static bool TryAuthorizationScript(Elsa3RewriteContext context, JsonElement value, out string body, out string reason)
    {
        body = string.Empty;
        reason = string.Empty;
        if (!Elsa3TypedValues.TryGetExpression(value, out var syntax, out var expression))
        {
            reason = "is stored in a form the conversion does not recognise";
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
            var variable = Elsa3ActivityNormalizer.ReadVariable(context, expression);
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
            ? "is a fixed Object value, which is a credential written in the workflow definition"
            : $"is a '{syntax}' expression, and only JavaScript or a variable read is combined with the request headers";
        return false;
    }

    /// <summary>A String variable, or an untyped one (Elsa 3's <c>Object</c>), can hold the header text Elsa 3 sent.</summary>
    private static bool CanHoldText(string? typeName)
    {
        // A generic CLR name (List`1[[System.String, …]]) reduces to its generic type, never to an argument's name.
        var simple = Elsa3TypedValues.SimpleTypeName(typeName ?? string.Empty).Trim();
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
                    // Elsa 3 set Authorization first and then added the map's own entry, which the header refuses.
                    if (map.Any(header => StringComparer.OrdinalIgnoreCase.Equals(header.Key, "Authorization")))
                    {
                        reason = "names an Authorization header of its own, which Elsa 3 could not send next to the Authorization input";
                        return false;
                    }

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

        // The member pass already made a JavaScript map a script that parses a string result (Elsa 3 read JSON text).
        if (Elsa3TypedValues.TryGetExpression(headers, out var syntax, out var expression) &&
            string.Equals(syntax, "JavaScript", StringComparison.OrdinalIgnoreCase) && expression.ValueKind == JsonValueKind.String)
        {
            source = expression.GetString()!;
            return true;
        }

        reason = $"is a '{syntax}' expression, and the conversion can add the header only to a JavaScript expression or a fixed JSON map";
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
