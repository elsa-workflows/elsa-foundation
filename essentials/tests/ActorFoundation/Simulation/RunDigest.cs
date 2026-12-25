using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Kernel.Sim;

/// <summary>
/// What one run did, as one short value: every act with its outcome, every store call a worker sent with its answer,
/// every turn with the messages it took, and the store's rows at the end. Two versions of the engine that behave the
/// same give the same digest for every seed. A sweep's totals cannot show that: a run that breaks no invariant always
/// counts the same number of actions, whatever its workers did.
/// </summary>
public sealed class RunDigest
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public void Add(string line)
    {
        var bytes = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(line.Length) + 1);
        var length = Encoding.UTF8.GetBytes(line, bytes);
        bytes[length++] = (byte)'\n';      // so that two lines never read as one
        _hash.AppendData(bytes, 0, length);
        ArrayPool<byte>.Shared.Return(bytes);
    }

    /// <summary>Adds how the run ended and what the store holds, and gives the digest.</summary>
    public string Close(InMemoryStore store, string? violation)
    {
        Add(violation ?? "idle");
        for (var partition = 0; partition < store.Partitions.Length; partition++)
            if (store.Partitions[partition] is { Epoch: > 0 } row)
                Add($"partition {partition}: owner {row.Owner}, epoch {row.Epoch}, position {row.Position}");
        foreach (var row in store.Instances.Values.OrderBy(row => row.Id, StringComparer.Ordinal)) Add(row.ToString());
        foreach (var row in store.Messages.Values.OrderBy(row => row.Seq))
            Add($"{row.Message} seq {row.Seq}, seen {row.Seen}, trial {row.Trial}, attempts {row.Attempts}, done {row.Done}, held {row.Held}");
        foreach (var row in store.Journal.Values.OrderBy(row => row.Partition).ThenBy(row => row.Position)) Add(row.ToString());
        foreach (var row in store.EventRows.OrderBy(row => row.Key.Key, StringComparer.Ordinal).ThenBy(row => row.Key.Id, StringComparer.Ordinal)) Add(row.Value.ToString());
        foreach (var row in store.Views.Values.OrderBy(row => row.Instance, StringComparer.Ordinal)) Add(row.ToString());
        return Close();
    }

    /// <summary>The digest of the lines added.</summary>
    public string Close()
    {
        using (_hash) return Convert.ToHexStringLower(_hash.GetHashAndReset().AsSpan(0, 16));
    }
}
