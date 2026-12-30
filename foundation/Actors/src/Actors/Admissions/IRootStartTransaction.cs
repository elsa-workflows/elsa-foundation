namespace Elsa.Actors.Admissions;

/// <summary>One open transaction that creates workflows.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public interface IRootStartTransaction : IStoreHeadTransaction
{
    /// <summary>The root that the operation started, while its receipt lives, or null.</summary>
    Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token);

    /// <summary>
    /// Writes the root's birth, its first message and the operation's receipt, which lives for <paramref name="keepFor"/>. When a
    /// live receipt already names another root, it writes nothing and returns that root; otherwise it returns null. It throws
    /// <see cref="Elsa.Actors.Durable.RootAdmissionRefused"/> when another root holds the start's exclusive key.
    /// </summary>
    Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token);
}
