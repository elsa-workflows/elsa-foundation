namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;

/// <summary>
/// The protection of one executable artifact in one persistence scope, keyed by the scope and artifact hashes. The
/// encoded scope key and artifact id restate the identity in full, and every read checks them against the hashes.
/// </summary>
internal sealed class RuntimeKernelExecutableProtectionEntity
{
    public string ScopeKeyHash { get; set; } = null!;
    public string ArtifactIdHash { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ArtifactId { get; set; } = null!;
    public long ActivatedAtUtcTicks { get; set; }
    public long? SupersededAtUtcTicks { get; set; }
    public long? ReleasedAtUtcTicks { get; set; }
    public string SchemaVersion { get; set; } = RuntimeKernelExecutableProtectionEfModule.SchemaVersion;
    public long Revision { get; set; }
}
