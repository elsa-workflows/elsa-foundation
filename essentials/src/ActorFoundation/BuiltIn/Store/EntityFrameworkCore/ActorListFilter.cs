using System.Security.Cryptography;
using System.Text;
using Kernel.Durable;
using Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

/// <summary>
/// The actor list's filters and orders as SQL, and the keys that let an index answer them. An engine supplies the tests on
/// its JSON columns.
/// </summary>
internal static class ActorListFilter
{
    // The two labels an index finds. A key only narrows the read: the label itself is always compared too.
    private const string DefinitionLabel = "definition";
    private const string CorrelationLabel = "correlationId";

    internal static byte[]? DefinitionKey(IEnumerable<KeyValuePair<string, string>> labels) => Key(labels, DefinitionLabel);

    internal static byte[]? CorrelationKey(IEnumerable<KeyValuePair<string, string>> labels) => Key(labels, CorrelationLabel);

    /// <summary>
    /// The conditions on list row <c>l</c> after its tenant, and its order. <paramref name="argument"/> adds a value to the
    /// command and returns its place in the text.
    /// </summary>
    internal static (string Conditions, string Order) Of(KernelDb db, ActorQuery query, ActorListBookmark after, Func<object, string> argument,
        Func<string, string> type, Func<KeyValuePair<string, string>, string> label)
    {
        var sql = new StringBuilder();
        void And(string condition) => sql.Append(" AND ").Append(condition);

        if (query.Status is { } status) And($"l.\"Status\" = {argument((int)status)}");
        if (query.From is { } from) And($"l.\"SortAt\" >= {argument(from)}");
        if (query.To is { } to) And($"l.\"SortAt\" <= {argument(to)}");
        if (query.Parked is { } parked) And(parked ? "l.\"ParkAt\" IS NOT NULL" : "l.\"ParkAt\" IS NULL");
        if (query.Type is { } name) And(type(name));
        foreach (var criterion in query.Labels ?? new Dictionary<string, string>())
        {
            if (HasKeys(db) && criterion.Key == DefinitionLabel) And($"l.\"DefinitionKey\" = {argument(Hash(criterion.Value))}");
            if (HasKeys(db) && criterion.Key == CorrelationLabel) And($"l.\"CorrelationKey\" = {argument(Hash(criterion.Value))}");
            And(label(criterion));
        }

        if (after.Reference is { } reference)
            And(query.Order switch
            {
                ActorListOrder.OldestFirst => $"(l.\"SortAt\", l.\"Reference\") > ({argument(after.SortAt)}, {argument(reference)})",
                ActorListOrder.NewestFirst => $"(l.\"SortAt\", l.\"Reference\") < ({argument(after.SortAt)}, {argument(reference)})",
                _ => $"l.\"Reference\" > {argument(reference)}"
            });
        return (sql.ToString(), query.Order switch
        {
            ActorListOrder.OldestFirst => "\"SortAt\", \"Reference\"",
            ActorListOrder.NewestFirst => "\"SortAt\" DESC, \"Reference\" DESC",
            _ => "\"Reference\""
        });
    }

    /// <summary>Whether the list keeps the sort time and the keys: only a store from the EF migrations does.</summary>
    internal static bool HasKeys(KernelDb db) => db.UsesMigrations;

    internal static bool NeedsTime(ActorQuery query) => query.Order != ActorListOrder.Reference || query.From is not null || query.To is not null;

    private static byte[]? Key(IEnumerable<KeyValuePair<string, string>> labels, string name)
    {
        foreach (var label in labels)
            if (label.Key == name) return Hash(label.Value);
        return null;
    }

    // A label holds up to 1 KiB of any UTF-16, which neither fits an index nor PostgreSQL text. Its encoded form does hash.
    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(DurableKeyJson.Write(value)));
}
