namespace Elsa.Actors.Admissions;

/// <summary>
/// A transaction of another store that the actor store can join, so that both commit together. Only a storage provider
/// looks inside; everyone else passes it on.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class SharedStoreTransaction(object providerTransaction)
{
    /// <summary>The transaction as the provider that opened it knows it.</summary>
    public object ProviderTransaction { get; } = providerTransaction ?? throw new ArgumentNullException(nameof(providerTransaction));
}
