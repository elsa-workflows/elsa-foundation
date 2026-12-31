namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>The marker row of a store: the versions that its rows were written in.</summary>
internal sealed class StoreVersionEntity
{
    internal const string Table = "elsa_engine_store_version";
    internal const int MarkerId = 1;
    internal const int StoreSchemaVersion = 3;
    internal const int MessageProtocolVersion = 160;
    internal const int JournalCodecVersion = 1;

    public int Id { get; set; }
    public int StoreSchema { get; set; }
    public int MessageProtocol { get; set; }
    public int JournalCodec { get; set; }

    internal StoreFormat Format => new(StoreSchema, MessageProtocol, JournalCodec);
}
