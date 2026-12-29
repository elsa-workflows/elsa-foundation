using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads as many of the first rows of a query as fit together, and always the first.</summary>
internal static class BoundedPage
{
    /// <summary>How many rows fit, how many bytes they take, and whether these are all rows of the query.</summary>
    internal static async Task<(int Rows, long Bytes, bool Complete)> MeasureAsync(IQueryable<long> sizes, int maxRows, long maxBytes, CancellationToken token)
    {
        var (rows, bytes) = (0, 0L);
        foreach (var size in await sizes.Take(maxRows + 1).ToListAsync(token))
        {
            if (rows > 0 && (rows == maxRows || bytes + size > maxBytes)) return (rows, bytes, false);
            (rows, bytes) = (rows + 1, bytes + size);
        }
        return (rows, bytes, true);
    }

    /// <summary>The rows that fit, and whether these are all rows of the query, which is certain only when nobody can change them meanwhile.</summary>
    internal static async Task<(List<T> Rows, bool Complete)> ReadAsync<T>(IQueryable<SizedRow<T>> ordered, int maxRows, long maxBytes, CancellationToken token)
    {
        var page = await MeasureAsync(ordered.Select(row => row.Bytes), maxRows, maxBytes, token);
        var (rows, bytes) = (new List<T>(page.Rows), 0L);
        if (page.Rows == 0) return (rows, page.Complete);
        // Other rows can have become the first ones meanwhile, so they are measured again.
        await foreach (var row in ordered.Take(page.Rows).AsAsyncEnumerable().WithCancellation(token))
        {
            bytes += row.Bytes;
            if (rows.Count > 0 && bytes > maxBytes) return (rows, false);
            rows.Add(row.Row);
        }
        return (rows, page.Complete);
    }
}

/// <summary>A row with the number of bytes it takes in a page.</summary>
internal sealed class SizedRow<T>
{
    internal required T Row { get; init; }

    internal required long Bytes { get; init; }
}
