using System.Text;

namespace Elsa.Persistence.EntityFramework.Tooling;

/// <summary>
/// Changes the idempotent script EF generates for PostgreSQL so that a script that fails leaves nothing behind (#6906). EF creates
/// the migration history table before its first transaction, where it stays when that transaction is rolled back.
/// </summary>
internal static class EfPostgreSqlScript
{
    /// <summary>The refusal code when EF's script does not start with the history table.</summary>
    public const string UnrecognisedShapeCode = "postgresql-script-shape-unrecognised";

    private const string TransactionStart = "START TRANSACTION;\n";

    /// <param name="module">The module the script is for, named in a refusal.</param>
    /// <param name="script">The script EF generated.</param>
    /// <param name="historyScript">The part of <paramref name="script"/> that creates the history table, and its schema when it has one.</param>
    /// <param name="precondition">SQL to run first in every transaction, or null. EF gives each migration a transaction of its own,
    /// and psql continues with the next one after an error unless <c>ON_ERROR_STOP</c> is set.</param>
    public static string Rewrite(string module, string script, string historyScript, string? precondition)
    {
        script = Lf(script);
        var history = Lf(historyScript).TrimEnd('\n') + "\n";
        if (!script.StartsWith(history, StringComparison.Ordinal))
        {
            throw EfToolingRefusal.Resolution(
                UnrecognisedShapeCode,
                $"'{module}' generated a PostgreSQL script that does not start with its migration history table, so no script was written.");
        }

        var start = TransactionStart + "\n" + (precondition is null ? "" : Lf(precondition).TrimEnd('\n') + "\n\n");
        var migrations = script[history.Length..].TrimStart('\n');
        var result = new StringBuilder(start).Append(history);
        if (migrations.StartsWith(TransactionStart, StringComparison.Ordinal))
            migrations = migrations[TransactionStart.Length..].TrimStart('\n');
        else
            result.Append("COMMIT;\n");

        result.Append('\n');
        return result.Append(precondition is null ? migrations : migrations.Replace("\n" + TransactionStart, "\n" + start, StringComparison.Ordinal)).ToString();
    }

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
