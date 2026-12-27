namespace Elsa.Actors.Core;

/// <summary>Storage coordinates supplied by the provider for one contribution in a committed revision.</summary>
/// <param name="Tenant">The tenant of the actor row being written.</param>
/// <param name="Reference">The exact reference of that actor creation.</param>
/// <param name="Revision">The revision being written.</param>
/// <param name="RecordedAt">The store clock in Unix milliseconds when the ownership check held.</param>
/// <param name="Ordinal">The one-based position among contributions of this data type in the turn.</param>
public readonly record struct ActorContributionContext(string Tenant, string Reference, long Revision, long RecordedAt, int Ordinal);

/// <summary>Maps a declared contribution to registered rows during the provider's synchronous write.</summary>
public interface IActorContributionMapper<T> where T : notnull
{
    /// <summary>Stage the rows for this contribution before returning. Only the provider can commit them.</summary>
    void Map(T data, ActorContributionContext context, IActorRowStager rows);
}

/// <summary>Accepts registered row types only during the provider's call to a mapper.</summary>
public interface IActorRowStager
{
    /// <summary>Stage one row of the exact registered type in the current batch.</summary>
    void Stage<TRow>(TRow row) where TRow : notnull;
}
