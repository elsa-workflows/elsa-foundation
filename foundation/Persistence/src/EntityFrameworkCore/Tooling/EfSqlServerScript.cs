namespace Elsa.Persistence.EntityFrameworkCore.Tooling;

/// <summary>
/// Changes the idempotent script EF generates for SQL Server so that a failure stops it and undoes the migration that failed
/// (#7149). By default <c>sqlcmd</c> continues after an error and reports success, and turns off a setting that some indexes need.
/// The script cannot count on its caller passing <c>-b</c> and <c>-I</c>.
/// </summary>
internal static class EfSqlServerScript
{
    /// <summary>The refusal code when EF's script does not start with the history table.</summary>
    public const string UnrecognisedShapeCode = "sqlserver-script-shape-unrecognised";

    private const string BatchEnd = "GO\n";
    private const string TransactionStart = "BEGIN TRANSACTION;\n";

    private const string Settings =
        """
        -- sqlcmd turns QUOTED_IDENTIFIER off, and filtered indexes need it. XACT_ABORT undoes the whole transaction after an error.
        SET QUOTED_IDENTIFIER ON;
        SET XACT_ABORT ON;
        GO


        """;

    /// <summary>
    /// State 127 makes <c>sqlcmd</c> exit with an error. <c>NOEXEC</c> skips the rest in a client that continues, such as SQL Server
    /// Management Studio.
    /// </summary>
    private const string StopAfterError =
        """

        IF @@ERROR <> 0
        BEGIN
            RAISERROR(N'The script stopped at the error above. Earlier migrations stay applied.', 16, 127);
            SET NOEXEC ON;
        END;
        GO

        """;

    private const string End =
        """

        SET NOEXEC OFF;
        GO

        """;

    /// <param name="module">The module the script is for, named in a refusal.</param>
    /// <param name="script">The script EF generated.</param>
    /// <param name="historyScript">The part of <paramref name="script"/> that creates the history table, and its schema when it has one.</param>
    /// <param name="precondition">SQL to run before everything else, or null. When it fails, nothing after it runs.</param>
    public static string Rewrite(string module, string script, string historyScript, string? precondition)
    {
        script = EfToolingLineEndings.Lf(script);
        var history = EfToolingLineEndings.Lf(historyScript).TrimEnd('\n') + "\n";
        if (!script.StartsWith(history + BatchEnd, StringComparison.Ordinal))
        {
            throw EfToolingRefusal.Resolution(
                UnrecognisedShapeCode,
                $"'{module}' generated a SQL Server script that does not start with its migration history table, so no script was written.");
        }

        // The history table joins the first migration's transaction, so that a failure there leaves nothing behind.
        var migrations = script[(history.Length + BatchEnd.Length)..].TrimStart('\n');
        if (migrations.StartsWith(TransactionStart, StringComparison.Ordinal))
            script = $"{TransactionStart}\n{history}\n{migrations[TransactionStart.Length..]}";

        if (precondition is not null)
            script = $"{EfToolingLineEndings.Lf(precondition).TrimEnd('\n')}\n{BatchEnd}\n{script}";

        script = script.TrimEnd('\n') + "\n";
        return Settings + script.Replace("\n" + BatchEnd, "\n" + BatchEnd + StopAfterError, StringComparison.Ordinal) + End;
    }
}
