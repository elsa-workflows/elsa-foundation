
namespace Elsa.Secrets.Core.Resolution;

/// <summary>
/// The runtime value-resolution boundary: resolves a <see cref="SecretReference"/> into a value at
/// point of use. Deliberately separate from <see cref="Management.ISecretAdministration"/> (the CRUD/lifecycle facade)
/// so hosts can override resolution and lifecycle independently (the store-vs-resolver split).
/// </summary>
public interface ISecretValueResolver
{
    Task<ResolvedSecret> ResolveAsync(string tenantId, SecretReference reference, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolve a managed field only when the same record supplying its value belongs to the expected owner.
    /// A resolver supporting only ordinary name references cannot establish ownership.
    /// </summary>
    Task<ResolvedSecret> ResolveOwnedAsync(
        string tenantId, string name, string ownerId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ResolvedSecret.Failure(SecretResolutionFailureCode.NotFound, "Secret not found."));
    }
}
