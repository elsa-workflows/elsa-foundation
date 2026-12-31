namespace Elsa.Secrets;

internal static class SecretsPermissions
{
    public const string Read = Core.Management.SecretAdministration.ReadPermission;
    public const string Write = Core.Management.SecretAdministration.WritePermission;
    public const string UpdateValue = Core.Management.SecretAdministration.RotatePermission;
    public const string Delete = Core.Management.SecretAdministration.DeletePermission;
    public const string Test = Core.Management.SecretAdministration.TestPermission;
    public const string Use = "secrets:use";
    public const string Import = "secrets:import";
    public const string Export = "secrets:export";
}
