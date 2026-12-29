using MinimalEndpoints;

namespace Elsa.Connections.OAuth;

internal sealed record OAuthCallbackQuery(
    string? Code = null,
    string? State = null,
    string? Error = null,
    [property: FromQuery("error_description")] string? ErrorDescription = null);
