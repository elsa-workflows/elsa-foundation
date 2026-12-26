namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;

internal sealed class RuntimeKernelExecutablePinEntity
{
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string Fingerprint { get; set; } = null!;
    public string ArtifactId { get; set; } = null!;
    public string ArtifactIdHash { get; set; } = null!;
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = RuntimeKernelExecutablePinEfModule.SchemaVersion;
    public long InsertionOrdinal { get; set; }
}

internal sealed class RuntimeKernelExecutablePinScanEntity
{
    public string ScopeKeyHash { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string SchemaVersion { get; set; } = RuntimeKernelExecutablePinEfModule.SchemaVersion;
    public long LastOrdinal { get; set; }
    public Guid Pass { get; set; }
    public long? Through { get; set; }
    public long AfterOrdinal { get; set; }
}
