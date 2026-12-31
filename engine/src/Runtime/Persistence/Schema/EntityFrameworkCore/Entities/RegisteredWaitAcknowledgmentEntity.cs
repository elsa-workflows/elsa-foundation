namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;

internal sealed class RegisteredWaitAcknowledgmentEntity
{
    public required string Id { get; set; }
    public required string Tenant { get; set; }
    public required string RunReference { get; set; }
    public required string SchemaVersion { get; set; }
}
