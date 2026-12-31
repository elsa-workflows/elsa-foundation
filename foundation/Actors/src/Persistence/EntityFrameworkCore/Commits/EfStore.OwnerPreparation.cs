namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    internal FoundationSelfIssuer? RootSelfIssuer { get; private set; }
    internal Func<string, string>? RootJobHandle { get; private set; }

    /// <summary>Reads the store's issuer key, which every owner needs before it binds a partition.</summary>
    internal async Task PrepareOwnerAsync(CancellationToken token)
    {
        byte[] key;
        await using (var snapshot = await StoreSnapshot.OpenAsync(create, token))
            key = (await StoreIssuer.FindAsync(snapshot.Engine, token) ?? throw StoreIssuer.Missing()).Key;
        lock (_workerBinding)
        {
            if (_owner is not null)
                throw new InvalidOperationException("The root owner is already bound.");
            RootSelfIssuer = new(seed => FoundationSelfSend.Handle(key, seed));
            RootJobHandle = seed => FoundationSelfSend.Handle(key, seed);
            if (ProtectChildBirths is not null) _rootChildIssuanceKey = key;
            _takesAttachedTestRuns = true;
            _rootChildReference = (tenant, address) => FoundationRootCreator.ReferenceFor(key, tenant, address);
            _rootChildMessageHandle = seed => FoundationSelfSend.Handle(key, "child-" + seed);
        }
    }
}
