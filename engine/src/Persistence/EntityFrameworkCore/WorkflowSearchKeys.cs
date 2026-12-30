using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Engine.Durable;


namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Projects the two workflow indexes and selects candidates for exact label comparison.</summary>
internal static class WorkflowSearchKeys
{
    private const string Definition = "definition";
    private const string Correlation = "correlationId";

    internal static (byte[]? First, byte[]? Second) Project(KeyValuePair<string, string>[] labels)
        => (First(labels, Definition), First(labels, Correlation));

    internal static (byte[]? First, byte[]? Second) Narrow(KeyValuePair<string, string> label) =>
        label.Key switch
        {
            Definition => (Encode(label.Value), null),
            Correlation => (null, Encode(label.Value)),
            _ => default
        };

    private static byte[]? First(KeyValuePair<string, string>[] labels, string name)
    {
        foreach (var label in labels)
            if (label.Key == name) return Encode(label.Value);
        return null;
    }

    // Labels allow any UTF-16. Hash the stored encoding so every provider compares the same code units.
    private static byte[] Encode(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(DurableKeyJson.Write(value)));
}
