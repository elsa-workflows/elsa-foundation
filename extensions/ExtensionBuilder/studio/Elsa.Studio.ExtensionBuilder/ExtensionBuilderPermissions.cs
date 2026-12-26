namespace Elsa.Studio.ExtensionBuilder;

/// <summary>
/// The host-control permissions that gate the Extension Builder bridge (#249, #256). The string values mirror the
/// backend's Extension Builder permission contribution.
/// </summary>
internal static class ExtensionBuilderPermissions
{
    public const string Read = "extension-builder:read";
    public const string Manage = "extension-builder:manage";
}
