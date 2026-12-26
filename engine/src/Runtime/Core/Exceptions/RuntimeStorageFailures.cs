using System.Data.Common;

namespace Elsa.Workflows.Runtime.Core.Exceptions;

/// <summary>Tells a database that is away for a moment from a defect, for every caller that retries or answers "try again".</summary>
internal static class RuntimeStorageFailures
{
    /// <summary>Whether the storage operation can succeed when it is tried again.</summary>
    /// <remarks>
    /// Entity Framework wraps a failure its provider calls temporary in an <see cref="InvalidOperationException"/>, and a
    /// Runtime store can wrap it once more, so the original failure decides. A cancelled operation is the caller's to judge.
    /// </remarks>
    internal static bool IsTransient(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is InvalidDataException) return false;
            if (cause is TimeoutException or DbException { IsTransient: true } || cause is DbException && IsBusySqlite(cause)) return true;
        }
        return false;
    }

    // SQLite reports busy (5) and locked (6) only by code, and this project references no database driver.
    private static bool IsBusySqlite(Exception error) =>
        error.GetType() is { Name: "SqliteException" } type && type.GetProperty("SqliteErrorCode")?.GetValue(error) is 5 or 6;
}
