namespace Elsa.Connections.Core.AuthenticationSchemes;

public sealed record AuthSchemeDescriptor(
    string Name,
    string DisplayName,
    IReadOnlyList<AuthSchemeField> Fields,
    bool HasInteractiveAuthorization,
    bool HasRefreshableState,
    bool HasRevocation,
    bool RequiresWritableStore);
