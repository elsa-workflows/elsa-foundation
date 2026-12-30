using System.Globalization;

namespace Elsa.Actors.Addressing;

/// <summary>
/// An address in the built-in runtime. The id embeds the partition, for example <c>3/order-17</c>.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct InstanceRef(string Id)
{
    public bool EventStartAddress => Id.StartsWith("e", StringComparison.Ordinal) && Id.IndexOf('/') > 1;
    public bool ChildAddress => Id.StartsWith('g');
    public bool GeneratedAddress => EventStartAddress || ChildAddress;
    public int Partition => int.Parse(Id.AsSpan(GeneratedAddress ? 1 : 0, Id.IndexOf('/') - (GeneratedAddress ? 1 : 0)), CultureInfo.InvariantCulture);
    public static InstanceRef ForEvent(int partition, string unique) => new($"e{partition}/{unique}");
    public static InstanceRef ForChild(int destination, int issuer, long epoch, long ordinal) =>
        new(FormattableString.Invariant($"g{destination}/child/{issuer}.{epoch}.{ordinal}"));

    public static InstanceRef In(int partition, string name) => new($"{partition}/{name}");

    /// <summary>A partition for a name, the same on every node: placement, the runtime's business.</summary>
    public static int Spread(string name, int partitions)
    {
        var hash = 2166136261;
        foreach (var c in name) hash = (hash ^ c) * 16777619;
        return (int)(hash % (uint)partitions);
    }
    public override string ToString() => Id;
}

/// <summary>An exact actor creation. Zero is the explicitly unqualified legacy protocol.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record CreationAddress(string Id, long Creation)
{
    /// <summary>Length-prefix the full physical address so user punctuation cannot change the split. Legacy IDs stay unqualified.</summary>
    public static string Origin(string actor, long creation) => creation > 0 ? FormattableString.Invariant($"c{actor.Length}_{actor}_{creation}") : actor;
}
