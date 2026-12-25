using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace Elsa.Workflows.Runtime.KernelHosting;

internal static class KernelStorageFailures
{
    /// <summary>Whether the storage operation can succeed when it is tried again.</summary>
    internal static bool IsTransient(Exception error)
    {
        // A Runtime store or a provider execution strategy can wrap the original failure. SQLite reports busy and locked by code.
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is InvalidDataException) return false;
            if (cause is OperationCanceledException or TimeoutException or DbException { IsTransient: true } or
                SqliteException { SqliteErrorCode: 5 or 6 })
                return true;
        }
        return false;
    }
}
