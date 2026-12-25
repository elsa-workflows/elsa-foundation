using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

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

    internal static async Task<(List<T> Rows, bool Complete)> ReadAsync<T>(IQueryable<T> ordered, Expression<Func<T, long>> size, int maxRows,
        long maxBytes, CancellationToken token)
    {
        var page = await MeasureAsync(ordered.Select(size), maxRows, maxBytes, token);
        return (page.Rows == 0 ? [] : await ordered.Take(page.Rows).ToListAsync(token), page.Complete);
    }
}
