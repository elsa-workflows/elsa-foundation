using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests;

/// <summary>What happens to the SQL Server script EF generates before it is written (#7149).</summary>
public sealed class EfSqlServerScriptTests
{
    private const string History = "IF OBJECT_ID(N'history') IS NULL\nBEGIN\n    CREATE TABLE history (id int);\nEND;\n";

    [Fact]
    public void The_history_table_is_created_inside_the_first_transaction()
    {
        var script = Rewrite($"{History}GO\n\nBEGIN TRANSACTION;\nfirst;\nCOMMIT;\nGO\n\n");

        Assert.Contains($"GO\n\nBEGIN TRANSACTION;\n\n{History}\nfirst;\nCOMMIT;\nGO\n", script, StringComparison.Ordinal);
    }

    /// <summary>sqlcmd runs the next batch after an error, so every batch of a migration needs the check behind it.</summary>
    [Fact]
    public void Every_batch_is_followed_by_the_check_that_stops_the_script()
    {
        var script = Rewrite($"{History}GO\n\nBEGIN TRANSACTION;\nfirst;\nCOMMIT;\nGO\n\nBEGIN TRANSACTION;\nsecond;\nCOMMIT;\nGO\n\n");

        Assert.Equal(2, script.Split("COMMIT;\nGO\n\nIF @@ERROR <> 0\n").Length - 1);
    }

    /// <summary>A migration may start with a statement SQL Server refuses inside a transaction, such as ALTER DATABASE.</summary>
    [Fact]
    public void A_script_that_starts_outside_a_transaction_keeps_the_history_table_in_its_own_batch()
    {
        var script = Rewrite($"{History}GO\n\nalter;\nGO\n\n");

        Assert.Contains($"GO\n\n{History}GO\n\nIF @@ERROR <> 0\n", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_line_endings_give_the_same_script()
    {
        var generated = $"{History}GO\n\nBEGIN TRANSACTION;\nfirst;\nCOMMIT;\nGO\n\n";

        Assert.Equal(Rewrite(generated), EfSqlServerScript.Rewrite("Module", Windows(generated), Windows(History), precondition: null));
    }

    [Fact]
    public void A_script_that_does_not_start_with_the_history_table_is_refused()
    {
        var refusal = Assert.Throws<EfToolingRefusal>(() => Rewrite("BEGIN TRANSACTION;\nfirst;\nCOMMIT;\nGO\n"));

        Assert.Equal(EfSqlServerScript.UnrecognisedShapeCode, refusal.Code);
        Assert.Contains("'Module'", refusal.Message, StringComparison.Ordinal);
    }

    private static string Rewrite(string script) => EfSqlServerScript.Rewrite("Module", script, History, precondition: null);

    private static string Windows(string text) => text.Replace("\n", "\r\n", StringComparison.Ordinal);
}
