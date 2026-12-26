using Elsa.Connections.Core;

namespace Elsa.Connections.Management;

internal static class ConnectionMetadataMapper
{
    public static ConnectionMetadata ToMetadata(this ConnectionDocument document) => new()
    {
        IncarnationId = string.IsNullOrWhiteSpace(document.Definition.IncarnationId) ? null : document.Definition.IncarnationId,
        Version = document.State.Version,
        TenantId = document.Definition.TenantId,
        Name = document.Definition.Name,
        DisplayName = document.Definition.DisplayName,
        TypeName = document.Definition.TypeName,
        AuthScheme = document.Definition.AuthScheme,
        Settings = document.Definition.Settings,
        SecretFieldNames = document.Definition.SecretFields.Keys.ToArray(),
        ManagedBy = document.Definition.ManagedBy,
        Owner = document.Definition.Owner,
        Status = document.State.Status,
        LastTestedAt = document.State.LastTestedAt,
        CreatedAt = document.State.CreatedAt,
        Tags = document.Definition.Tags
    };
}
