namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

// The same parameters are part of every relational node upsert. A readable family currently has one
// version, represented in invariant decimal. Additional versions use ascending comma-separated values.
internal static class NodeAdvertisement
{
    internal const string Columns = "\"ReadableStoreSchema\", \"ReadableMessageProtocol\", \"ReadableJournalCodec\"";
    internal const string Parameters = "{1}, {2}, {3}";
    internal const string Update = "\"ReadableStoreSchema\" = {1}, \"ReadableMessageProtocol\" = {2}, \"ReadableJournalCodec\" = {3}";

    internal static object[] Arguments(string node) => [node, .. Current];

    private static readonly object[] Current = [Text(StoreFormat.Current.StoreSchema), Text(StoreFormat.Current.MessageProtocol), Text(StoreFormat.Current.JournalCodec)];

    private static string Text(int version) => version.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
