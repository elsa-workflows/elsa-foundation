using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests;

/// <summary>What happens to the PostgreSQL script EF generates before it is written (#6906).</summary>
public sealed class EfPostgreSqlScriptTests
{
    private const string History = "CREATE TABLE IF NOT EXISTS history (id text);\n";

    [Fact]
    public void The_history_table_is_created_inside_the_first_transaction()
    {
        var script = Rewrite($"{History}\nSTART TRANSACTION;\n\nfirst;\nCOMMIT;\n\n");

        Assert.Equal($"START TRANSACTION;\n\n{History}\nfirst;\nCOMMIT;\n\n", script);
    }

    /// <summary>EF gives each migration its own transaction, and psql may run the next one after a refusal.</summary>
    [Fact]
    public void A_precondition_comes_first_in_every_transaction()
    {
        var script = Rewrite($"{History}\nSTART TRANSACTION;\n\nfirst;\nCOMMIT;\n\nSTART TRANSACTION;\nsecond;\nCOMMIT;\n\n", "check;");

        Assert.Equal(
            $"START TRANSACTION;\n\ncheck;\n\n{History}\nfirst;\nCOMMIT;\n\nSTART TRANSACTION;\n\ncheck;\n\nsecond;\nCOMMIT;\n\n",
            script);
    }

    /// <summary>A migration may start with a statement PostgreSQL refuses inside a transaction, such as CREATE INDEX CONCURRENTLY.</summary>
    [Fact]
    public void A_script_that_starts_outside_a_transaction_gets_one_for_the_history_table_only()
    {
        var script = Rewrite($"{History}\nconcurrently;\n\nSTART TRANSACTION;\nsecond;\nCOMMIT;\n", "check;");

        Assert.Equal(
            $"START TRANSACTION;\n\ncheck;\n\n{History}COMMIT;\n\nconcurrently;\n\nSTART TRANSACTION;\n\ncheck;\n\nsecond;\nCOMMIT;\n",
            script);
    }

    [Fact]
    public void Windows_line_endings_give_the_same_script()
    {
        var generated = $"{History}\nSTART TRANSACTION;\n\nfirst;\nCOMMIT;\n\n";

        Assert.Equal(
            Rewrite(generated, "check;"),
            EfPostgreSqlScript.Rewrite("Module", Windows(generated), Windows(History), Windows("check;")));
    }

    [Fact]
    public void A_script_that_does_not_start_with_the_history_table_is_refused()
    {
        var refusal = Assert.Throws<EfToolingRefusal>(() => Rewrite("START TRANSACTION;\nfirst;\nCOMMIT;\n"));

        Assert.Equal(EfPostgreSqlScript.UnrecognisedShapeCode, refusal.Code);
        Assert.Contains("'Module'", refusal.Message, StringComparison.Ordinal);
    }

    private static string Rewrite(string script, string? precondition = null) =>
        EfPostgreSqlScript.Rewrite("Module", script, History, precondition);

    private static string Windows(string text) => text.Replace("\n", "\r\n", StringComparison.Ordinal);
}
