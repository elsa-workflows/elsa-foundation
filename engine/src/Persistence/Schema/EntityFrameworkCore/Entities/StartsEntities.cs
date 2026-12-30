using System.ComponentModel.DataAnnotations;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;











internal sealed class PreparedStartEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    public string Actor { get; set; } = "";
    public int Partition { get; set; }
    public string Operation { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string? Executable { get; set; }
    public long Deadline { get; set; }
    public long? FirstRevision { get; set; }
}

internal sealed class PreparedWaitReceiptEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public string Request { get; set; } = "";
    public string Cohort { get; set; } = "";
    public int Count { get; set; }
}

internal sealed class RootResponseEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public string ResponseKey { get; set; } = "";
    public long CapturedAt { get; set; }
    public bool Present { get; set; }
    public byte[]? Payload { get; set; }
}
