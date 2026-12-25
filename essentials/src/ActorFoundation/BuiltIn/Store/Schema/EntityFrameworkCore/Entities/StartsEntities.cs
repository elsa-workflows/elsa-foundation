using System.ComponentModel.DataAnnotations;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>The single row that holds the key for signing actor references.</summary>
internal sealed class ReferenceIssuerEntity
{
    public bool Singleton { get; set; }
    public byte[] Key { get; set; } = [];
    public int PartitionCount { get; set; }
}

/// <summary>The start of one top-level or child actor. Its reference never changes.</summary>
internal sealed class RootBirthEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    public int Partition { get; set; }
    public long Creation { get; set; }
    public string Creator { get; set; } = "";
    public long FirstRevision { get; set; }
    public string Fingerprint { get; set; } = "";
    [MaxLength(KeyLength.Name)] public string? Executable { get; set; }
}

/// <summary>The answer given to a start, so that a repeated start gets the same answer.</summary>
internal sealed class StartReceiptEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Until { get; set; }
}

/// <summary>A message sent directly to an actor, kept to recognise a duplicate.</summary>
internal sealed class DirectReceiptEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public long Until { get; set; }
}

/// <summary>The actor that currently holds a caller's key.</summary>
internal sealed class KeyBindingEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string KeyDigest { get; set; } = "";
    public byte[] KeyBytes { get; set; } = [];
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    public int Partition { get; set; }
    public long Generation { get; set; }
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public long ReuseAfter { get; set; }
}

/// <summary>The answer given to a start by key.</summary>
internal sealed class KeyReceiptEntity
{
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public long Generation { get; set; }
    public string Reference { get; set; } = "";
}

/// <summary>A start that is reserved and waits for its executable to be protected.</summary>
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

/// <summary>The answer given to a request to wait for a group of prepared starts.</summary>
internal sealed class PreparedWaitReceiptEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public string Request { get; set; } = "";
    public string Cohort { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>The response an actor captured for the caller that is waiting for it.</summary>
internal sealed class RootResponseEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public string ResponseKey { get; set; } = "";
    public long CapturedAt { get; set; }
    public bool Present { get; set; }
    public byte[]? Payload { get; set; }
}

/// <summary>How far ending an actor's children has progressed.</summary>
internal sealed class ChildCascadeEntity
{
    public string? Jobs { get; set; }
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public int Cursor { get; set; }
    public string Children { get; set; } = "";
}
