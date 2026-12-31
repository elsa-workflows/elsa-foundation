using System.Globalization;
using Elsa.Agent.Core;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;

namespace Elsa.Agent.Connections;

internal sealed record AgentConnectionProfile(Uri Endpoint, string ModelId, int MaximumOutputTokens, bool StructuredResults, bool TemperatureSupported, string IncarnationId)
{
    internal static AgentConnectionProfile Read(IResolvedConnection connection, string connectionType, AgentModelReference? model)
    {
        if (connection.TypeName != connectionType || connection.Owner != ConnectionOwners.Tenant || connection.Status != ConnectionStatuses.Ready ||
            connection.AuthScheme != HttpAuthSchemes.ApiKey || connection.Version < 1 ||
            !Guid.TryParseExact(connection.IncarnationId, "N", out var incarnation) || incarnation == Guid.Empty ||
            !connection.Settings.TryGetValue("endpoint", out var value) || !Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            endpoint.AbsolutePath != "/" || connection.Hosts.Kind == AllowedHostsPolicy.AnyKind || !connection.Hosts.Allows(endpoint) ||
            !connection.Settings.TryGetValue("modelId", out var modelId) || string.IsNullOrWhiteSpace(modelId) || modelId.Length > 256 ||
            modelId.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not ('-' or '_' or '.')) || model is not null && model.ModelId != modelId ||
            !connection.Settings.TryGetValue("maximumOutputTokens", out var maximum) || !int.TryParse(maximum, NumberStyles.None, CultureInfo.InvariantCulture, out var tokens) || tokens is < 1 or > 1_000_000 ||
            !connection.Settings.TryGetValue("structuredResults", out var structured) || !bool.TryParse(structured, out var supports) ||
            !connection.Settings.TryGetValue("temperatureSupported", out var temperature) || !bool.TryParse(temperature, out var supportsTemperature))
            throw Unavailable();
        return new(endpoint, modelId, tokens, supports, supportsTemperature, connection.IncarnationId!);
    }

    /// <summary>Refuses a key that can't be sent as an HTTP header.</summary>
    internal static void CheckCredential(SensitiveValue key)
    {
        if (key.IsEmpty || key.Reveal().Any(x => x < ' ' || x > '~')) throw Unavailable();
    }

    /// <summary>One error for every reason, so that a caller can't learn which check failed.</summary>
    internal static InvalidOperationException Unavailable() => new("The model connection does not satisfy the authorized agent profile.");
}
