using System.Text;

namespace Elsa.Persistence.EntityFrameworkCore.Tooling;

/// <summary>
/// Rewrites the idempotent SQL <c>MySql.EntityFrameworkCore</c> generates into the only form MySQL will
/// actually execute. Oracle's <c>MySQLHistoryRepository.GetBeginIfNotExistsScript</c> and
/// <c>GetEndIfScript</c> are a verbatim copy of the SQL Server ones, so EF emits
/// <c>IF NOT EXISTS(…)</c> / <c>BEGIN</c> / <c>END;</c> at the top level of the script — a shape MySQL's
/// grammar allows only inside a stored routine, so a real server rejects the whole file with
/// <c>ERROR 1064</c> before it applies anything
/// (<see href="https://bugs.mysql.com/bug.php?id=121043">MySQL Bug #121043</see>, open and unassigned,
/// unchanged since 8.0.33 and still present in 10.0.9). Without this, <c>dotnet elsa persistence script
/// --provider MySql</c> writes an artifact no DBA can run.
/// </summary>
/// <remarks>
/// <para>
/// <b>Stop rewriting the guards when MySQL Bug #121043 is fixed</b> — specifically, when the engine this build binds
/// emits its own <c>THEN</c> / <c>END IF</c>, and the routine they have to live in, rather than SQL Server's
/// <c>BEGIN</c> / <c>END;</c>. Nothing here is a design choice worth keeping: it exists only because the
/// generator upstream is wrong. That day arrives loudly rather than silently — <see cref="Rewrite"/> refuses
/// any shape it does not recognise, so a fixed upstream fails <c>script --provider MySql</c> with
/// <see cref="UnrecognisedShapeCode"/> naming this type, instead of quietly double-wrapping a script that no
/// longer needs it.
/// </para>
/// <para>
/// MySQL also commits every schema change at once, so nothing can be undone after a failure (#7149). The procedure therefore looks
/// for tables that are in the way before it changes anything. They come from a run that failed half-way, or belong to something else.
/// </para>
/// <para>
/// The rewrite is a pure function of its arguments — no clock, no environment, no culture-sensitive
/// formatting, LF only — because the artifact's per-file <c>sha256</c>, <c>script-check</c>'s byte
/// comparison and the artifact's determinism guarantee all read what comes out of it.
/// </para>
/// </remarks>
internal static class EfMySqlIdempotentScript
{
    /// <summary>
    /// The refusal code <c>script</c> reports when the generated MySQL text is not the shape this rewrite
    /// knows how to convert. Named so a failing run is searchable, and so this file is findable from it.
    /// </summary>
    public const string UnrecognisedShapeCode = "mysql-script-shape-unrecognised";

    /// <summary>
    /// The <c>DELIMITER</c> the procedure body is quoted with, so its own <c>;</c> characters do not end the
    /// enclosing <c>CREATE PROCEDURE</c>. It is a client directive — the <c>mysql</c> CLI and this
    /// repository's <c>SqlScriptSplitting.SplitMySqlStatements</c> both consume it and never send it.
    /// </summary>
    private const string Delimiter = "//";

    private const string GuardPrefix = "IF NOT EXISTS(";
    private const string BlockOpen = "BEGIN";
    private const string BlockClose = "END;";
    private const string TransactionStart = "START TRANSACTION;";
    private const string TransactionCommit = "COMMIT;";
    private const string Indent = "    ";
    private const string ProcedurePrefix = "elsa_migrate_";

    /// <summary>Named so that no column in a migration has the same name: inside a procedure, a variable hides a column.</summary>
    private const string ConflictVariable = "elsa_table_in_the_way";

    /// <summary>MySQL's maximum identifier length, which the procedure name has to stay inside.</summary>
    private const int MaxIdentifierLength = 64;

    /// <summary>
    /// The header the rewritten file carries, so a DBA reading the artifact knows why a stored procedure is
    /// there, and why the transaction EF wrapped the migrations in is not.
    /// </summary>
    private static readonly string[] Header =
    [
        "-- The migration guards below run inside a stored procedure: MySQL accepts IF ... THEN only within a",
        "-- routine (MySQL Bug #121043). Applying this file therefore needs CREATE ROUTINE and ALTER ROUTINE on",
        "-- this database, alongside the usual DDL rights; the procedure is dropped again on the way out.",
        "-- EF's START TRANSACTION/COMMIT pair is deliberately not carried over: MySQL commits implicitly on",
        "-- every DDL statement, so an explicit transaction here would promise an atomicity it cannot deliver."
    ];

    /// <summary>Returns <paramref name="script"/> in the form MySQL executes.</summary>
    /// <param name="module">The module the script is for. It names the procedure.</param>
    /// <param name="script">The script EF generated.</param>
    /// <param name="historyTable">The name of the module's migration history table.</param>
    /// <param name="historyScript">The part of <paramref name="script"/> that creates that table.</param>
    /// <param name="migrations">Every migration of the module, in order.</param>
    /// <param name="precondition">SQL to run in the procedure before it changes anything, or null.</param>
    /// <exception cref="Exception">
    /// An <c>EfToolingRefusal</c> carrying <see cref="UnrecognisedShapeCode"/> when the generated text is not
    /// the shape described above. Half-converted SQL is never returned: a refusal costs the artifact, which is
    /// recoverable, where a silently mis-converted one is not.
    /// </exception>
    public static string Rewrite(
        string module,
        string script,
        string historyTable,
        string historyScript,
        IReadOnlyList<EfMySqlMigration> migrations,
        string? precondition)
    {
        // EF builds its script with Environment.NewLine and this runs before EfToolingLineEndings.Utf8Lf
        // normalizes it, so the endings a Windows run produces are folded here rather than matched for.
        script = EfToolingLineEndings.Lf(script);
        historyScript = EfToolingLineEndings.Lf(historyScript).TrimEnd('\n') + "\n";
        if (!script.StartsWith(historyScript, StringComparison.Ordinal))
            throw Unrecognised(module, $"line 1: {script.Split('\n')[0]}");

        var body = RewriteGuards(script.Split('\n'), historyScript.Count(character => character == '\n'), module);
        // A script with no guard at all — a module with no migrations yet — carries nothing MySQL would
        // reject, so it is handed back exactly as generated rather than wrapped in an empty procedure.
        if (body.Count == 0)
            return script;

        var name = ProcedureName(module);
        var builder = new StringBuilder();
        foreach (var line in Header)
            builder.Append(line).Append('\n');

        // The leading DROP is what makes the file re-runnable after a run that failed part-way: the trailing
        // one never ran, so the routine is still there. It is also the statement that puts ALTER ROUTINE on
        // the privilege list, because MySQL checks that before it checks whether the routine exists.
        builder.Append($"DROP PROCEDURE IF EXISTS `{name}`;\nDELIMITER {Delimiter}\nCREATE PROCEDURE `{name}`()\n{BlockOpen}\n");
        string[] checks = precondition is null ? [] : [.. EfToolingLineEndings.Lf(precondition).TrimEnd('\n').Split('\n'), ""];
        foreach (var line in ConflictCheck(module, historyTable, migrations).Concat(checks).Concat(historyScript.Split('\n')))
            builder.Append(line.Length == 0 ? line : Indent + line).Append('\n');
        foreach (var line in body)
            builder.Append(line).Append('\n');
        builder.Append($"END {Delimiter}\nDELIMITER ;\nCALL `{name}`();\nDROP PROCEDURE `{name}`;\n");
        return builder.ToString();
    }

    /// <summary>
    /// The statements that stop the procedure when a table exists that a migration still has to create. The history table may not
    /// exist yet, and a query that names it would then fail.
    /// </summary>
    private static IEnumerable<string> ConflictCheck(string module, string historyTable, IReadOnlyList<EfMySqlMigration> migrations)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        var pending = new List<string>();
        foreach (var migration in migrations)
        {
            var created = migration.CreatedTables.Where(tables.Add).ToArray();
            if (created.Length > 0)
                pending.Add($"{NotApplied(migration.Guard)} AND table_name IN ({Literals(created)})");
        }

        if (pending.Count == 0)
            return [];

        const string select = $"SELECT MIN(table_name) INTO {ConflictVariable} FROM information_schema.tables WHERE table_schema = DATABASE()";
        return
        [
            $"DECLARE {ConflictVariable} varchar(128);",
            "",
            "-- MySQL cannot undo a schema change, so look for tables that are in the way before the first one.",
            $"IF EXISTS(SELECT * FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = {Literals([historyTable])}) THEN",
            $"{Indent}{select} AND (",
            .. pending.Select((condition, index) => $"{Indent}{Indent}{(index == 0 ? "" : "OR ")}{condition}"),
            $"{Indent});",
            "ELSE",
            $"{Indent}{select}",
            $"{Indent}{Indent}AND table_name IN ({Literals(tables)});",
            "END IF;",
            $"IF {ConflictVariable} IS NOT NULL THEN",
            // MySQL allows 128 characters in a message. A table name takes at most 64.
            $"{Indent}SET {ConflictVariable} = CONCAT('Nothing was changed. A table exists but has no migration: ', {ConflictVariable});",
            $"{Indent}SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = {ConflictVariable};",
            "END IF;",
            ""
        ];

        string NotApplied(string guard)
        {
            var condition = EfToolingLineEndings.Lf(guard).Split('\n')[0];
            return condition.StartsWith(GuardPrefix, StringComparison.Ordinal) ? condition["IF ".Length..] : throw Unrecognised(module, condition);
        }

        static string Literals(IEnumerable<string> names) => string.Join(", ", names.Select(name => $"'{name.Replace("'", "''", StringComparison.Ordinal)}'"));
    }

    /// <summary>
    /// Converts each <c>IF NOT EXISTS(…)</c> / <c>BEGIN</c> / <c>END;</c> block into the
    /// <c>IF NOT EXISTS(…) THEN</c> / <c>END IF;</c> a routine body takes, indented one level for the
    /// procedure it is about to sit in, and drops EF's transaction statements. Every line is accounted for:
    /// anything outside that vocabulary is refused rather than copied through, because a statement this does
    /// not recognise is one it cannot promise it placed correctly.
    /// </summary>
    private static List<string> RewriteGuards(string[] lines, int start, string module)
    {
        var body = new List<string>();
        var inBlock = false;
        for (var index = start; index < lines.Length; index++)
        {
            var line = lines[index];
            // The DELIMITER the procedure is quoted with must not occur inside it: the mysql client and this
            // repository's own splitter would both end the CREATE PROCEDURE early. Nothing EF emits for these
            // migrations contains it — there is no migrationBuilder.Sql anywhere in src/, so the only string
            // literals are migration ids and a product version — so this refuses a future statement that
            // does, rather than mis-splitting it.
            if (line.Contains(Delimiter, StringComparison.Ordinal))
                throw Unrecognised(module, $"line {index + 1}: {line}");

            // A blank line is whitespace in any position. The ones EF puts between blocks are kept, so the
            // procedure body reads like the script it came from; a run of them before the first guard is not.
            if (line.Length == 0)
            {
                if (body.Count > 0)
                    body.Add(string.Empty);
                continue;
            }

            if (inBlock)
            {
                if (line == BlockClose)
                {
                    body.Add(Indent + "END IF;");
                    inBlock = false;
                    continue;
                }

                if (!line.StartsWith(Indent, StringComparison.Ordinal))
                    throw Unrecognised(module, $"line {index + 1}: {line}");

                body.Add(Indent + line);
                continue;
            }

            if (line == TransactionStart || line == TransactionCommit)
                continue;

            if (!line.StartsWith(GuardPrefix, StringComparison.Ordinal) || !line.EndsWith(')'))
                throw Unrecognised(module, $"line {index + 1}: {line}");
            if (index + 1 >= lines.Length || lines[index + 1] != BlockOpen)
                throw Unrecognised(module, $"line {index + 1}: {line}");

            body.Add(Indent + line + " THEN");
            index++;
            inBlock = true;
        }

        if (inBlock)
            throw Unrecognised(module, $"line {lines.Length}: the script ends inside a '{BlockOpen}' block.");

        while (body.Count > 0 && body[^1].Length == 0)
            body.RemoveAt(body.Count - 1);

        return body;
    }

    /// <summary>
    /// One procedure per module, named from the same slug the module's file is named from. Pomelo uses a
    /// single fixed <c>MigrationsScript</c> for every script it generates, which two of this host's module
    /// artifacts applied to one database at the same time would collide on: the second <c>CREATE PROCEDURE</c>
    /// fails, or the first one's <c>DROP</c> pulls the routine out from under the second one's <c>CALL</c>.
    /// </summary>
    private static string ProcedureName(string module)
    {
        var name = ProcedurePrefix + EfMigrationPlan.Slug(module);
        // Slug lower-cases and maps '.' to '-'; a third-party [EfModule] name can
        // still carry anything else, including the backtick that quotes this identifier.
        if (name.Length > MaxIdentifierLength || !name.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))
        {
            throw EfToolingRefusal.Resolution(
                UnrecognisedShapeCode,
                $"'{module}' cannot be scripted for MySQL: its idempotent script needs a stored procedure, and " +
                $"'{name}' is not a MySQL identifier of at most {MaxIdentifierLength} characters drawn from a-z, 0-9, '-' and '_'.");
        }

        return name;
    }

    private static EfToolingRefusal Unrecognised(string module, string detail) =>
        EfToolingRefusal.Resolution(
            UnrecognisedShapeCode,
            $"'{module}' generated MySQL that {nameof(EfMySqlIdempotentScript)} does not recognise, so no script was written. " +
            "It rewrites the top-level 'IF NOT EXISTS(...) / BEGIN / END;' MySql.EntityFrameworkCore emits " +
            "(MySQL Bug #121043) into a stored procedure, and refuses rather than emit half-converted SQL. " +
            "If the engine now emits 'THEN'/'END IF' itself, that bug is fixed and the rewrite of the guards should be deleted.",
            [detail]);
}

/// <summary>What the MySQL script checks about one migration before it changes anything.</summary>
/// <param name="Guard">EF's start of a block that runs only while the migration is not applied.</param>
/// <param name="CreatedTables">The tables the migration creates.</param>
internal sealed record EfMySqlMigration(string Guard, IReadOnlyList<string> CreatedTables);
