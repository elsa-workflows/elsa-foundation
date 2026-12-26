using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>#7141 on PostgreSQL: values that the database never holds, through a wait that another host may end.</summary>
public sealed partial class EnginePublishedExecuteTests
{
    [SkippableTheory]
    [InlineData(PersistenceMode.Balanced, false)]
    [InlineData(PersistenceMode.Balanced, true)]
    [InlineData(PersistenceMode.Durable, false)]
    [InlineData(PersistenceMode.Durable, true)]
    public async Task PostgreSql_never_holds_a_memory_only_value_or_one_that_a_storage_driver_keeps(PersistenceMode mode, bool anotherHostResumes)
    {
        const string memory = WellKnownRuntimeDurableValueStorageDrivers.Memory, blob = RememberingStorageDriver.Key;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        // Every host reaches the same blob store.
        var driver = new RememberingStorageDriver();
        var executable = BurstRun.Compile(new()
            {
                Mode = mode,
                Inputs =
                [
                    new("Card", new("String"), isRequired: true) { StorageDriverKey = memory },
                    new("Letter", new("String"), isRequired: true) { StorageDriverKey = blob },
                    new("Plain", new("String"), isRequired: true)
                ],
                OutputDrivers = new() { ["CardBefore"] = blob, ["LetterAfter"] = blob }
            },
            Sequence("root",
                Set("card", "card", Request("value", "Card")),
                Set("letter", "letter", Request("value", "Letter")),
                Set("plain", "plain", Request("value", "Plain")),
                SetOutput("card-before", "CardBefore", VariableRead("value", "card")),
                Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")]),
                SetOutput("card-after", "CardAfter", VariableRead("value", "card")),
                SetOutput("letter-after", "LetterAfter", VariableRead("value", "letter"))),
            StoredVariable(memory, "card", "Card", "declared default", "String"),
            StoredVariable(blob, "letter", "Letter", alias: "String"),
            Variable("plain", "Plain", alias: "String"));
        await using var host = await OneNodeHost.StartAsync("stored_values", atomicAdmission: true, [executable], token,
            configureServices: services => services.AddSingleton<IRuntimeDurableValueStorageDriver>(driver));

        var run = await host.StartRunAsync(token, new() { ["Card"] = "canary-card", ["Letter"] = "canary-letter", ["Plain"] = "canary-plain" });
        while (!await host.IsWaitingAsync(token)) await Task.Delay(5, token);
        await AssertStoredAsync();
        if (anotherHostResumes) await host.RestartAsync(null, token);
        await host.Events.PublishAsync("event:acme.paid", null, new("paid-1"), token);
        await host.WaitForEndAsync(run, token);
        await AssertStoredAsync();

        var details = await host.ReadDetailsAsync(run, token);
        Assert.Equal(["CardAfter=declared default", "CardBefore=canary-card", "LetterAfter=canary-letter"], details.Outputs
            .OrderBy(output => output.Key, StringComparer.Ordinal).Select(output => $"{output.Key}={output.Value.Value}"));
        Assert.Equal(["Card=Memory-only values are not saved.", "Letter=canary-letter", "Plain=canary-plain"], details.Variables!
            .Select(variable => $"{variable.Name}={variable.RedactionReason ?? variable.Value.ToString()}"));

        async Task AssertStoredAsync()
        {
            // The value that nothing protects shows that the search finds one.
            Assert.NotEqual("", await TablesHoldingAsync("canary-plain"));
            Assert.Equal("", await TablesHoldingAsync("canary-card"));
            Assert.Equal("", await TablesHoldingAsync("canary-letter"));
        }

        // A row's text shows a bytea column as hexadecimal.
        Task<string> TablesHoldingAsync(string value) => host.ReadAsync($"""
            SELECT coalesce(string_agg(tablename, ', '), '') AS "Value" FROM pg_tables WHERE schemaname = 'public' AND
                (xpath('/row/found/text()', query_to_xml(format('SELECT count(*) AS found FROM %I row WHERE row::text ~ %L',
                    tablename, {value} || '|' || encode(convert_to({value}, 'UTF8'), 'hex')), false, true, '')))[1]::text <> '0'
            """, token);
    }
}
