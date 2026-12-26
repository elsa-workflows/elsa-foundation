using Nuplane.Abstractions;
using Nuplane.Abstractions.PackageStoreProtection;

namespace Elsa.Studio.Hosting.Distribution;

// Omit the retired package before Nuplane builds a graph that could also contain supported add-ons.
internal sealed class StudioDesiredPackageSource(IDesiredPackageSource inner) : IScopedDesiredPackageSource
{
    public async Task<IReadOnlyList<PackageRequest>> GetDesiredAsync(CancellationToken cancellationToken) =>
        ExcludeRetiredPackages(await inner.GetDesiredAsync(cancellationToken));

    public async Task<IReadOnlyList<PackageRequest>> GetDesiredAsync(PackageStoreOperationBorrow borrow, CancellationToken cancellationToken)
    {
        var requests = inner switch
        {
            IScopedDesiredPackageSource scoped => await scoped.GetDesiredAsync(borrow, cancellationToken),
            IPackagePathIndependentDesiredPackageSource independent => await independent.GetDesiredAsync(cancellationToken),
            _ => throw new PackageStoreAdmissionException(PackageStoreAdmissionReason.UnsupportedParticipant,
                "A Studio package source must support scoped access or be independent of package paths.")
        };
        return ExcludeRetiredPackages(requests);
    }

    private static IReadOnlyList<PackageRequest> ExcludeRetiredPackages(IEnumerable<PackageRequest> requests) =>
        requests.Where(request => !RetiredStudioPackageGate.IsRetired(request.Id)).ToArray();
}
