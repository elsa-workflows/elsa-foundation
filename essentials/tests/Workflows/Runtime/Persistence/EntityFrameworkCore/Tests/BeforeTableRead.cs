using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

internal sealed class BeforeTableRead(string tableName, Func<Task> beforeRead, int skippedReads = 0) : DbCommandInterceptor
{
    private int reads;
    private int callbacks;

    public int Callbacks => Volatile.Read(ref callbacks);
    public string? TriggeredCommand { get; private set; }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains(tableName, StringComparison.OrdinalIgnoreCase) &&
            Interlocked.Increment(ref reads) == skippedReads + 1)
        {
            Interlocked.Increment(ref callbacks);
            TriggeredCommand = command.CommandText;
            await beforeRead();
        }

        return result;
    }
}
