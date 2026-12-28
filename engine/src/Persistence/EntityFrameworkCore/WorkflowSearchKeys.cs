using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Projects the two workflow indexes and selects candidates for exact label comparison.</summary>
internal static class WorkflowSearchKeys
{
    private const string Definition = "definition";
    private const string Correlation = "correlationId";

    internal static void Project(ActorListItemEntity item, KeyValuePair<string, string>[] labels)
    {
        item.DefinitionKey = First(labels, Definition);
        item.CorrelationKey = First(labels, Correlation);
    }

    internal static IQueryable<ActorListItemEntity> Narrow(IQueryable<ActorListItemEntity> runs, KeyValuePair<string, string> label)
    {
        if (label.Key == Definition)
        {
            var key = Encode(label.Value);
            return runs.Where(run => run.DefinitionKey == key);
        }
        if (label.Key == Correlation)
        {
            var key = Encode(label.Value);
            return runs.Where(run => run.CorrelationKey == key);
        }
        return runs;
    }

    private static byte[]? First(KeyValuePair<string, string>[] labels, string name)
    {
        foreach (var label in labels)
            if (label.Key == name) return Encode(label.Value);
        return null;
    }

    // Labels allow any UTF-16. Hash the stored encoding so every provider compares the same code units.
    private static byte[] Encode(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(DurableKeyJson.Write(value)));
}
