using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Kernel.Sim;

/// <summary>
/// What one run did, as one short value: every act with its outcome, every store call a worker sent with its answer,
/// every turn with the messages it took, every reply a worker sent to a caller, and at the end what each caller got and
/// which rows the store holds. Two versions of the engine that behave the same give the same digest for every seed.
/// A sweep's totals cannot show that: a run that breaks no invariant always counts the same number of actions,
/// whatever its workers did.
/// </summary>
/// <param name="trace">Receives every line that goes into the digest, so that two runs can be compared line by line.</param>
public sealed class RunDigest(TextWriter? trace = null)
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public void Add(string line)
    {
        trace?.WriteLine(line);
        var bytes = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(line.Length) + 1);
        var length = Encoding.UTF8.GetBytes(line, bytes);
        bytes[length++] = (byte)'\n';      // so that two lines never read as one
        _hash.AppendData(bytes, 0, length);
        ArrayPool<byte>.Shared.Return(bytes);
    }

    /// <summary>
    /// How the run ended: its violation, what each caller got, and the store's rows. A record adds its public members,
    /// so a column that only the engine reads is covered through the calls and turns it leads to, not here.
    /// </summary>
    public void AddEnd(World world, string? violation)
    {
        Add(violation ?? "idle");
        foreach (var (process, request, instance) in world.Asked)
            Add($"request {request.Id} on {process} for {instance}: done {request.Done}, status {request.Status}, error {request.Error}, {request.Responses} responses, {request.Ends} ends, answer {request.Answer}");
        var store = world.Store;
        for (var partition = 0; partition < store.Partitions.Length; partition++)
            if (store.Partitions[partition] is { Epoch: > 0 } row)
                Add($"partition {partition}: owner {row.Owner}, epoch {row.Epoch}, position {row.Position}, projected {store.Projection[partition]}, deleted {store.Deleted[partition]}");
        foreach (var (name, node) in store.Nodes.OrderBy(node => node.Key, StringComparer.Ordinal)) Add($"node {name}: seen {node.SeenAt}, lease until {node.LeaseUntil}");
        foreach (var row in store.Instances.Values.OrderBy(row => row.Id, StringComparer.Ordinal)) Add(row.ToString());
        foreach (var row in store.Messages.Values.OrderBy(row => row.Seq))
            Add($"{row.Message} seq {row.Seq}, seen {row.Seen}, trial {row.Trial}, attempts {row.Attempts}, done {row.Done}, held {row.Held}, kept by {row.KeptBy}, dead letter {row.ParkDeadLetter}");
        foreach (var row in store.Journal.Values.OrderBy(row => row.Partition).ThenBy(row => row.Position)) Add(row.ToString());
        foreach (var row in store.Subscriptions.OrderBy(row => row.Key, StringComparer.Ordinal).ThenBy(row => row.Instance, StringComparer.Ordinal).ThenBy(row => row.Wait, StringComparer.Ordinal)) Add(row.ToString());
        foreach (var row in store.EventRows.Values.Concat(store.FoundationEvents.Values).OrderBy(row => row.Key, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal)) Add(row.ToString());
        foreach (var row in store.Views.Values.OrderBy(row => row.Instance, StringComparer.Ordinal)) Add(row.ToString());
    }

    /// <summary>The digest of the lines added. Nothing can be added after it.</summary>
    public string Close()
    {
        var digest = Convert.ToHexStringLower(_hash.GetHashAndReset().AsSpan(0, 16));
        _hash.Dispose();
        return digest;
    }
}
