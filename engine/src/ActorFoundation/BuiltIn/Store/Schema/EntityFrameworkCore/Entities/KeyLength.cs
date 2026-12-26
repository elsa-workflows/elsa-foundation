namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>
/// The most characters in each kind of key column. An index of SQL Server holds 1,700 bytes and one of MySQL 3,072, which is
/// 768 characters, so every key column has a limit. A clustered index of SQL Server holds only 900 bytes, so its widest primary
/// keys are not clustered.
/// </summary>
internal static class KeyLength
{
    internal const int Tenant = 64;

    /// <summary>A SHA-256 hash in hexadecimal digits: references, occurrences and operations are stored that way.</summary>
    internal const int Digest = 64;

    internal const int Guid = 36;

    /// <summary>The name that a host gives a worker pool.</summary>
    internal const int Pool = 64;

    /// <summary>
    /// An actor's id: its partition, its tenant, a word such as <c>_occurrence_</c> and a digest, at most 163 characters. The key of
    /// an event wait holds an event key, an actor and a name, so 191 is also the most that MySQL leaves room for.
    /// </summary>
    internal const int Actor = 191;

    /// <summary>A name that a workflow or a caller chooses. The engine admits no longer one.</summary>
    internal const int Name = 256;

    /// <summary>An event key after its tenant and a separator.</summary>
    internal const int EventKey = Tenant + 1 + Name;

    /// <summary>An actor's id, a name and what the engine adds to tell two messages apart.</summary>
    internal const int Message = 512;

    /// <summary>The id of an activity in a run, which the engine numbers.</summary>
    internal const int Activity = 64;
}
