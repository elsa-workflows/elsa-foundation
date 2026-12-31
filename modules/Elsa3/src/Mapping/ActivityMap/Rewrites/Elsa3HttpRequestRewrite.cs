using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Mapping.Conversion;
using Microsoft.Extensions.Options;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// What a Send HTTP Request needs beyond its member rules: the Elsa 3 host's time-out (#6341) and its credentials (#6339).
/// </summary>
/// <remarks>
/// <para>Elsa 3 took the time-out from the host's HTTP client, so the export does not hold it. Elsa 4 waits 60 seconds unless
/// the activity says otherwise, so the host's own time-out is written on the activity, and an unknown one is refused.</para>
/// <para>Elsa 3 sent <c>Authorization</c> as a request header. Elsa 4 takes credentials from an http connection only, and its
/// host refuses a credential header when a workflow is saved, published or run. So an <c>Authorization</c> that can hold a value is refused here,
/// with guidance to use a connection, and so is each credential header named in a fixed request header map. A null or blank
/// <c>Authorization</c> converts: Elsa 3 added no header for it.</para>
/// </remarks>
internal sealed class Elsa3HttpRequestRewrite(IOptions<Elsa3ConversionOptions> options) : IElsa3NodeRewrite
{
    private const string AuthorizationMember = "Authorization";
    private const string HeadersKey = "RequestHeaders";
    private const string ProxyAuthorizationHeader = "Proxy-Authorization";
    private const string TimeoutKey = "Timeout";

    private const string ConnectionGuidance =
        "In Elsa 3, clear Authorization on this activity and run the migration again. Then, in Elsa 4, create an http connection that holds the credential for this endpoint and select it in the Connection input of the converted activity. Until that is done, the request goes out without the credential.";

    private const string HeaderGuidance =
        "In Elsa 3, remove the Authorization entry from the request headers and run the migration again. Then, in Elsa 4, create an http connection that holds the credential for this endpoint and select it in the Connection input of the converted activity. Until that is done, the request goes out without the credential.";

    private const string OneCredentialGuidance =
        " A connection holds one credential, and this request uses more than one. Change the request so that it needs one credential before you use a connection for it.";

    private const string RunTimeCredentialGuidance =
        " A connection holds a stored credential. If the workflow obtains the credential while it runs, a connection cannot replace it, and this request cannot be converted as it is.";

    // The other headers the Elsa 4 host refuses (SendHttpRequest's CredentialHeaders), each with what replaces it.
    private static readonly (string Name, string Guidance)[] OtherCredentialHeaders =
    [
        ("X-Api-Key", "In Elsa 3, remove the X-Api-Key entry from the request headers and run the migration again. Then, in Elsa 4, create an http connection that uses the API key scheme with the header name 'X-Api-Key' and select it in the Connection input of the converted activity. Until that is done, the request goes out without the key."),
        ("Cookie", "In Elsa 3, remove the Cookie entry from the request headers and run the migration again. If the cookie is one fixed value, then, in Elsa 4, create an http connection that uses the API key scheme with the header name 'Cookie' and select it in the Connection input of the converted activity. Until that is done, the request goes out without the cookie. A connection cannot follow a session cookie that changes; use another way to sign in to that endpoint."),
        (ProxyAuthorizationHeader, "In Elsa 3, remove the Proxy-Authorization entry from the request headers and run the migration again. This header signs in to a network proxy, so set up the proxy and its login on the Elsa 4 host.")
    ];

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.HttpRequest;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        SetTimeout(context);
        RefuseCredentials(context);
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

    private static void RefuseCredentials(Elsa3RewriteContext context)
    {
        var names = context.TryGetProperty(HeadersKey, out var headersProperty, out var headers) ? FixedHeaderNames(headers) : [];
        var hasAuthorization = context.TryGetProperty(AuthorizationMember, out var property, out var authorization) && !IsUnset(authorization);
        // An Object value is text written in the definition, as a Literal is.
        string? fixedText = null;
        var isFixed = hasAuthorization &&
            (Elsa3TypedValues.TryGetLiteral(authorization, out fixedText) || Elsa3ActivityNormalizer.TryGetObjectExpression(authorization, out fixedText));
        if (isFixed && string.IsNullOrWhiteSpace(fixedText))
            hasAuthorization = false; // Elsa 3 added no header for a blank value.

        // A proxy login is no credential of the endpoint, so it does not compete for the connection.
        var credentials = OtherCredentialHeaders.Count(header => header.Name != ProxyAuthorizationHeader && names.Contains(header.Name)) +
            (hasAuthorization || names.Contains(AuthorizationMember) ? 1 : 0);
        var oneCredential = credentials > 1 ? OneCredentialGuidance : "";

        if (names.Contains(AuthorizationMember))
            context.Error(HttpAuthorizationLiteral,
                "The request headers hold an Authorization entry typed into the workflow. Elsa 4 takes credentials from an http connection only, and the conversion does not copy a credential that is written in the workflow definition.",
                HeaderGuidance + oneCredential, Elsa3ConversionDiagnostics.JsonName(headersProperty));

        foreach (var (name, guidance) in OtherCredentialHeaders.Where(header => names.Contains(header.Name)))
            context.Error(ValueOutsideContract,
                $"The request headers hold a {name} entry typed into the workflow. Elsa 4 does not send that header from the request headers, because it carries a credential, so the converted request would stop with an error.",
                name == ProxyAuthorizationHeader ? guidance : guidance + oneCredential, Elsa3ConversionDiagnostics.JsonName(headersProperty));

        if (hasAuthorization && isFixed)
            context.Error(HttpAuthorizationLiteral,
                $"Input '{property}' holds a credential typed into the workflow as fixed text. Elsa 3 sent it as the Authorization header. Elsa 4 has no Authorization input, and the conversion does not copy a credential that is written in the workflow definition.",
                ConnectionGuidance + oneCredential, property);
        else if (hasAuthorization)
            context.Error(ValueOutsideContract,
                $"Input '{property}' computes the Authorization header when the workflow runs. Elsa 4 has no Authorization input and takes credentials from an http connection only, so the converted request would stop with an error.",
                ConnectionGuidance + RunTimeCredentialGuidance + oneCredential, property);
    }

    /// <summary>The header names of a fixed map, ignoring case. A script's names are not known here.</summary>
    private static HashSet<string> FixedHeaderNames(JsonElement headers)
    {
        if (!Elsa3ActivityNormalizer.TryGetObjectExpression(headers, out var json) && !Elsa3TypedValues.TryGetLiteral(headers, out json))
            return [];
        try
        {
            return JsonNode.Parse(json ?? "{}") is JsonObject map ? new(map.Select(header => header.Key), StringComparer.OrdinalIgnoreCase) : [];
        }
        catch (Exception invalid) when (invalid is JsonException or ArgumentException)
        {
            return []; // The member pass refuses a map it cannot read.
        }
    }

    // A blank script or template evaluated to null or white space in Elsa 3, which added no header.
    // A Literal or Object without a value is null, whatever serialized memory reference rides along (Elsa 3 ignores it on an input).
    private static bool IsUnset(JsonElement value) =>
        value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || Elsa3TypedValues.IsNullLiteral(value) || !Elsa3TypedValues.IsBound(value) ||
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty("expression", out var literal) && literal.ValueKind == JsonValueKind.Object &&
        literal.TryGetProperty("type", out var literalType) && literalType.ValueKind == JsonValueKind.String && literalType.GetString() is "Literal" or "Object" &&
        (!literal.TryGetProperty("value", out var literalValue) || literalValue.ValueKind == JsonValueKind.Null) ||
        Elsa3TypedValues.IsExpression(value) && Elsa3TypedValues.TryGetExpression(value, out _, out var source) &&
        source.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(source.GetString());
}
