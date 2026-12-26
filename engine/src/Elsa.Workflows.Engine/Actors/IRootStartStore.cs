namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// Starts in one engine store. <see cref="RootStartAdmission"/> holds the rules; a store supplies transactions and rows. An exception
/// rolls a transaction back. A store may run the work again after it lost a lock, so the work must not keep anything from an earlier run.
/// </summary>
internal interface IRootStartStore
{
    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it. With <paramref name="readOnly"/> the work writes nothing and the
    /// store does not wait for the right to write.
    /// </summary>
    Task<T> RunAsync<T>(Func<IRootStartTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token);
}

/// <summary>One open transaction that creates workflows.</summary>
internal interface IRootStartTransaction
{
    /// <summary>The store's clock, in Unix milliseconds.</summary>
    Task<long> ReadClockAsync(CancellationToken token);

    Task<RootIssuer> ReadIssuerAsync(CancellationToken token);

    /// <summary>The root that the operation started, while its receipt lives, or null.</summary>
    Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token);

    /// <summary>
    /// Writes the root's birth, its first message and the operation's receipt, which lives for <paramref name="keepFor"/>. When a
    /// live receipt already names another root, it writes nothing and returns that root; otherwise it returns null. It throws
    /// <see cref="Elsa.Workflows.Engine.Durable.RootAdmissionRefused"/> when another root holds the start's exclusive key.
    /// </summary>
    Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token);
}
