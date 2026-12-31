using System.Security.Cryptography;

namespace Elsa.Endurance.Cluster;

/// <summary>
/// What every host of the cluster is configured with: the PostgreSQL preset of the Essentials image, and the settings that an
/// administrator adds for a cluster in Production.
/// </summary>
internal sealed class HostConfiguration
{
    public const string AdminPassword = "Endurance123!";

    private const string Feature = "CShells__Shells__default__Features__";

    public HostConfiguration(EnduranceSettings settings)
    {
        File.WriteAllLines(EnvironmentFile = Path.GetFullPath(Path.Combine(settings.Output, "hosts.env")),
        [
            .. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Essentials", "postgresql.env")),
            "Elsa__Persistence__EntityFramework__Migrate__Policy=AutoMigrate",
            "Elsa__Cluster__Membership__EntityFrameworkCore__Enabled=true",
            "Elsa__Cluster__Membership__EntityFrameworkCore__Provider=PostgreSql",
            "Elsa__DataProtection__EntityFrameworkCore__Enabled=true",
            "Elsa__DataProtection__EntityFrameworkCore__Provider=PostgreSql",
            $"{Feature}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword={AdminPassword}",
            $"{Feature}FoundationIdentityOpenIddict__SigningKey={SigningKey()}",
            $"{Feature}WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey={RandomKey()}",
            $"{Feature}Secrets__EncryptionKey={RandomKey()}",
            "Elsa__ModuleManagement__Enabled=true",
            $"Elsa__ModuleManagement__ApiKey={ManagementKey}",
            .. from status in (string[])["Finished", "Cancelled", "Faulted"]
               select $"{Feature}WorkflowsRuntimeHosting__{status}RetentionSeconds={(int)settings.Retention.TotalSeconds}",
            "Logging__LogLevel__Default=Warning",
            "Logging__LogLevel__CShells=Warning",
            "Logging__LogLevel__Nuplane=Warning",
            "Logging__Console__FormatterName=simple",
            "Logging__Console__FormatterOptions__TimestampFormat=yyyy-MM-dd HH:mm:ss.fff "
        ]);
    }

    public string EnvironmentFile { get; }

    public string ManagementKey { get; } = RandomKey();

    private static string SigningKey()
    {
        using var key = RSA.Create(2048);
        return Convert.ToBase64String(key.ExportPkcs8PrivateKey());
    }

    private static string RandomKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}
