using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>The keys by which an index finds the listed workflows of one definition, or with one correlation id.</summary>
internal static class ActorListKeys
{
    internal static byte[]? OfDefinition(IEnumerable<KeyValuePair<string, string>> labels) => Of(labels, "definition");

    internal static byte[]? OfCorrelation(IEnumerable<KeyValuePair<string, string>> labels) => Of(labels, "correlationId");

    // A label holds up to 1 KiB of any UTF-16, which neither fits an index nor PostgreSQL text. Its encoded form does hash.
    private static byte[]? Of(IEnumerable<KeyValuePair<string, string>> labels, string name)
    {
        foreach (var label in labels)
            if (label.Key == name) return SHA256.HashData(Encoding.UTF8.GetBytes(DurableKeyJson.Write(label.Value)));
        return null;
    }
}
