namespace Elsa.Connections.Core.AuthenticationSchemes;

public sealed record AuthSchemeField(
    string Name,
    string DisplayName,
    bool Sensitive,
    string EditorHint,
    bool Required = true);
