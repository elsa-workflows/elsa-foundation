using System.Data.Common;
using System.Globalization;

namespace Elsa.Persistence.Core;

/// <summary>Tells a database that is away for a moment from a defect, for every caller that retries or answers "try again".</summary>
public static class DatabaseFailures
{
    /// <summary>Whether the operation can succeed when it is tried again, because the database was busy or could not be reached.</summary>
    /// <remarks>
    /// Entity Framework wraps a failure its provider calls temporary in an <see cref="InvalidOperationException"/>, and a store can wrap it
    /// once more, so the original failure decides. A cancelled operation is the caller's to judge.
    /// </remarks>
    public static bool IsTemporary(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is InvalidDataException) return false;
            if (cause is TimeoutException || cause is DbException failure && (failure.IsTransient || HasTemporaryCode(failure))) return true;
        }
        return false;
    }

    // Only Npgsql says itself whether a failure is temporary. The other drivers have codes, and this project references no driver.
    private static bool HasTemporaryCode(DbException failure)
    {
        return failure.GetType().Name switch
        {
            // Busy or locked.
            "SqliteException" => Read("SqliteErrorCode") is 5 or 6,
            // From class 20 on, the connection is lost. The rest: a timeout, a lost lock, a database that starts, stops or lacks memory, and the
            // limits of Azure SQL. A login also fails (18456) while its database starts or stops.
            "SqlException" => Read("Class") is >= 20 || Read("Number") is -2 or 701 or 921 or 922 or 942 or 1205 or 1222 or 4060 or 6005 or 8645 or
                8651 or 10928 or 10929 or 17142 or 18401 or 18456 or 40197 or 40501 or 40613 or 49918 or 49919 or 49920,
            // Too many connections, an unreachable or stopping server, a lost connection, a lost lock, a timeout.
            "MySqlException" => failure.InnerException is IOException || Read("Number") is 1040 or 1042 or 1053 or 1158 or 1159 or 1160 or 1161 or
                1205 or 1213 or 1927 or 2002 or 2003 or 2006 or 2013 or 3024 or 3032 or 4031,
            _ => false
        };

        int Read(string property) => Convert.ToInt32(failure.GetType().GetProperty(property)?.GetValue(failure), CultureInfo.InvariantCulture);
    }
}
