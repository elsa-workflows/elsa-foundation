using Elsa.Secrets.Core.Management.List;

namespace Elsa.Secrets;

internal static class SecretsPermissions
{
    public const string Read = SecretInventoryScope.ReadPermission;
    public const string Write = "secrets:write";
    public const string UpdateValue = "secrets:update-value";
    public const string Delete = "secrets:delete";
    public const string Test = "secrets:test";
    public const string Use = "secrets:use";
    public const string Import = "secrets:import";
    public const string Export = "secrets:export";
}
