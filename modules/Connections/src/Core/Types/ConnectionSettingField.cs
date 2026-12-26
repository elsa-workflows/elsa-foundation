namespace Elsa.Connections.Core.Types;

public sealed record ConnectionSettingField(
    string Name,
    string DisplayName,
    string EditorHint,
    bool Required = false);
