using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Reads or perturbs the installed marker using the provider's actual format and table mapping.</summary>
public sealed class StoreMarker
{
    private readonly StoreVersionEntity _row;
    private StoreMarker(StoreVersionEntity row) => _row = row;
    public const string Table = StoreVersionEntity.Table;
    public static int CurrentProtocol => StoreFormat.Current.MessageProtocol;
    public int Id => _row.Id;
    public int MessageProtocol => _row.MessageProtocol;
    public bool IsCurrent => _row.Format == StoreFormat.Current;
    public string Format => _row.Format.ToString();

    public static async Task<StoreMarker> ReadAsync(ActorDb db, CancellationToken token, bool track = false)
    {
        var query = track ? db.StoreVersions.AsTracking() : db.StoreVersions.AsNoTracking();
        return new(await query.SingleAsync(row => row.Id == StoreVersionEntity.MarkerId, token));
    }

    public static async Task<StoreMarker> OnlyAsync(ActorDb db, CancellationToken token) =>
        new(await db.StoreVersions.AsNoTracking().SingleAsync(token));

    public void AddTo(ActorDb db) => db.StoreVersions.Add(_row);

    public static Task<int> DeleteAsync(ActorDb db, CancellationToken token, int id = StoreVersionEntity.MarkerId) =>
        db.StoreVersions.Where(row => row.Id == id).ExecuteDeleteAsync(token);

    public static Task<int> SetProtocolAsync(ActorDb db, int protocol, CancellationToken token, int id = StoreVersionEntity.MarkerId) =>
        db.StoreVersions.Where(row => row.Id == id).ExecuteUpdateAsync(row => row.SetProperty(x => x.MessageProtocol, protocol), token);

    public static Task HoldSqliteFormatAsync(ActorDb db, CancellationToken token) => SqliteDialect.Instance.HoldFormatAsync(db, token);
    public static Task RequireAsync(ActorDb db, CancellationToken token) => EfStore.RequireStoreVersionsAsync(db, token);
}
