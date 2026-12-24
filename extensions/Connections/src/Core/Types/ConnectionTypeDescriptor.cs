namespace Elsa.Connections.Core.Types;

public sealed record ConnectionTypeDescriptor(
    string Name,
    string DisplayName,
    IReadOnlyList<string> SupportedSchemes,
    IReadOnlyList<ConnectionSettingField> Settings,
    AllowedHostsPolicy Hosts,
    bool RequiresWritableStore = false);
