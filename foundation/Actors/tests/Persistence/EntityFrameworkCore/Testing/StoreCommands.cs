using System.Data.Common;
using System.Text.RegularExpressions;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Recognizes a statement of the store, whichever database it is written for.</summary>
public static partial class StoreCommands
{
    /// <summary>The statement without the quotes around names.</summary>
    public static string Plain(this DbCommand command) => Quote().Replace(command.CommandText, "");

    /// <summary>Whether the statement holds rows of <paramref name="table"/> until its transaction ends.</summary>
    public static bool Holds(this DbCommand command, string table) =>
        Regex.IsMatch(command.Plain(), $@"FROM {table} (WITH \(XLOCK|WHERE [^()]*? FOR UPDATE)");

    /// <summary>Whether the statement changes rows of <paramref name="table"/>. EF names the table after the changes on SQL Server.</summary>
    public static bool Updates(this DbCommand command, string table) =>
        Regex.IsMatch(command.Plain(), $@"(^|;)\s*UPDATE (\w+\s+SET .*\sFROM )?{table}\b", RegexOptions.Singleline);

    /// <summary>Whether the statement passes over rows that another transaction holds.</summary>
    public static bool SkipsHeld(this DbCommand command) =>
        command.CommandText.Contains("SKIP LOCKED", StringComparison.Ordinal) || command.CommandText.Contains("READPAST", StringComparison.Ordinal);

    /// <summary>Whether the statement measures stored text in bytes.</summary>
    public static bool CountsBytes(this DbCommand command) =>
        command.CommandText.Contains("octet_length", StringComparison.Ordinal) || command.CommandText.Contains("DATALENGTH(", StringComparison.Ordinal);

    [GeneratedRegex("""["`\[\]]""")]
    private static partial Regex Quote();
}
