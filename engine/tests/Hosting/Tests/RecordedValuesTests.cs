using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>What a run records of its steps' values, and what the store does with it afterwards.</summary>
public sealed class RecordedValuesTests : IAsyncLifetime
{
    private static readonly BoundScope Tenant = EmbeddedActorTenant.Bind("default");
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("elsa-recorded-values-");
    private SqliteEmbeddedFoundation _store = null!;

    private string DatabasePath => Path.Combine(_directory.FullName, "engine.db");

    public Task InitializeAsync()
    {
        _store = new SqliteEmbeddedFoundation(DatabasePath, "recorded-values", WorkflowActor.ActorType);
        return _store.PrepareStoreAsync((connection, stop) => EngineMigrations.ApplyAsync("Sqlite", connection, new(), cancellationToken: stop), CancellationToken.None);
    }

    public Task DisposeAsync()
    {
        _directory.Delete(recursive: true);
        return Task.CompletedTask;
    }

    private static WorkflowExecutable Orders() => Executable(Sequence("root",
            Set("assign", "v-status", Literal("value", "paid", "String")),
            WriteLine("log", VariableRead("text", "v-status")),
            Set("clear", "v-status", Literal("value", null))),
        Variable("v-status", "Status"));

    [Fact]
    public async Task A_published_workflow_records_nothing_unless_it_chooses_to()
    {
        var run = await RunAsync(Orders());

        foreach (var step in new[] { "assign", "log", "clear" }) Assert.Empty(await ListAsync(run, step));
    }

    [Fact]
    public async Task A_workflow_that_records_keeps_the_complete_value_of_every_input_and_variable_change()
    {
        var run = await RunAsync(WithValueRecording(Orders()));

        Assert.Equal(["Input value = \"paid\"", "Variable v-status = \"paid\""], await DescribeAsync(run, "assign"));
        Assert.Equal(["Input text = \"paid\""], await DescribeAsync(run, "log"));
        // A recorded null is a value. It is not the same as nothing recorded.
        Assert.Equal(["Input value = null", "Variable v-status = null"], await DescribeAsync(run, "clear"));
    }

    [Fact]
    public async Task A_container_records_its_inputs_and_each_pass_of_a_loop_records_its_own_values()
    {
        var run = await RunAsync(WithValueRecording(Executable(Node("each", Types.ForEach, [Literal("Collection", new[] { "a", "b" })],
            Structure("elsa.foreach.structure", new { body = "pass", iterationValues = new[] { "currentItem", "currentIndex" } }),
            [Slot("ForEach.Body", Sequence("pass", Set("item", "v-last", VariableRead("value", "currentItem", scope: "each"))))]), Variable("v-last", "Last"))));

        Assert.Equal(["Input Collection = [\"a\",\"b\"]"], await DescribeAsync(run, "each"));
        Assert.Equal(["\"a\"", "\"b\""], await PayloadsAsync("""SELECT CAST("Payload" AS TEXT) FROM "elsa_engine_recorded_value" WHERE "Kind" = 2 ORDER BY "Revision", "Ordinal" """));
    }

    [Fact]
    public async Task A_reusable_activity_records_an_input_that_takes_its_default()
    {
        var run = await RunAsync(WithValueRecording(Executable(
            Sequence("root", MappingStructureTests.Graph("approve", out _, bindsAmount: false)), Variable("v-out", "out"))));

        Assert.Equal(["Input amount = 5", "Output echo = 5", "Output result = 5"],
            (await DescribeAsync(run, "approve")).Where(value => !value.StartsWith("Variable", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_reusable_activity_records_no_value_for_an_output_that_it_did_not_write()
    {
        var run = await RunAsync(WithValueRecording(Executable(
            Sequence("root", MappingStructureTests.Graph("approve", out _, writesResult: false)), Variable("v-out", "out"))));

        Assert.Equal(["Output echo = 7"], (await DescribeAsync(run, "approve")).Where(value => value.StartsWith("Output", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_host_that_does_not_record_overrules_the_workflow()
    {
        var run = await RunAsync(WithValueRecording(Orders()), hostRecords: false);

        Assert.Empty(await ListAsync(run, "assign"));
    }

    [Fact]
    public async Task A_test_run_records_without_being_asked_and_sets_no_period()
    {
        var run = await RunAsync(Orders(), testRun: true);

        Assert.Equal(["Input value = \"paid\"", "Variable v-status = \"paid\""], await DescribeAsync(run, "assign"));
        Assert.Equal(0, await ScalarAsync("""SELECT count(*) FROM "elsa_engine_recorded_value" WHERE "ExpiresAt" IS NOT NULL"""));
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData(7, 7)]
    [InlineData(400, 30)]     // the host's period is also the longest one
    public async Task A_published_run_keeps_its_values_for_the_workflows_period_within_the_hosts(int? workflowDays, int expectedDays)
    {
        await RunAsync(WithValueRecording(Orders(), workflowDays));

        Assert.Equal(TimeSpan.FromDays(expectedDays).TotalMilliseconds,
            await ScalarAsync("""SELECT DISTINCT "ExpiresAt" - "RecordedAt" FROM "elsa_engine_recorded_value" """));
    }

    [Fact]
    public async Task A_value_that_does_not_fit_in_the_turn_is_recorded_without_its_payload()
    {
        var text = new string('x', 100);
        var run = await RunAsync(WithValueRecording(Executable(Sequence("root",
            WriteLine("large", Literal("text", text, "String")), WriteLine("small", Literal("text", "fits", "String"))))), turnBytes: 50);

        var large = Assert.Single(await ListAsync(run, "large"));
        Assert.Equal((ActorRecordedValueStatus.TooLarge, text.Length + 2), (large.Status, large.Size));
        Assert.Null((await ReadAsync(run, large))!.Payload);
        Assert.Equal(["Input text = \"fits\""], await DescribeAsync(run, "small"));
    }

    [Fact]
    public async Task A_large_value_takes_less_room_than_its_text_and_is_read_back_whole()
    {
        var text = string.Concat(Enumerable.Repeat("a line of the order\n", 1_000));
        var run = await RunAsync(WithValueRecording(Executable(Sequence("root", Set("assign", "v-order", Literal("value", text, "String"))),
            Variable("v-order", "Order"))), turnBytes: 100_000, runBytes: 100_000);

        Assert.Equal(["Input value", "Variable v-order"], (await ListAsync(run, "assign")).Select(value => $"{value.Kind} {value.Key}"));
        foreach (var value in await ListAsync(run, "assign"))
            Assert.Equal(text, JsonSerializer.Deserialize<string>((await ReadAsync(run, value))!.Payload));
        Assert.Equal(0, await ScalarAsync("""SELECT count(*) FROM "elsa_engine_recorded_value" WHERE length("Payload") > 1000"""));
    }

    [Fact]
    public async Task What_earlier_turns_recorded_counts_towards_the_limit_of_the_run()
    {
        var text = new string('x', 30);
        var run = await RunAsync(WithValueRecording(Executable(Sequence("root",
            WriteLine("before", Literal("text", text, "String")), Node("wait", Types.Delay, [Literal("Duration", "00:00:00.010", "String")]),
            WriteLine("after", Literal("text", text, "String"))))), runBytes: 40);

        var (before, after) = (Assert.Single(await ListAsync(run, "before")), Assert.Single(await ListAsync(run, "after")));
        Assert.True(after.Revision > before.Revision);
        Assert.Equal((ActorRecordedValueStatus.Recorded, ActorRecordedValueStatus.TooLarge), (before.Status, after.Status));
    }

    [Fact]
    public async Task A_withheld_value_is_recorded_without_its_payload_or_size()
    {
        var sensitive = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true);
        var run = await RunAsync(WithValueRecording(Executable(Sequence("root", Set("assign", "v-token", Literal("value", "secret", "String"))),
            new RuntimeVariableDeclaration("v-token", "Token", new("String"), sensitive))));

        var variable = Assert.Single(await ListAsync(run, "assign"), value => value.Kind == ActorRecordedValueKind.Variable);
        Assert.Equal((ActorRecordedValueStatus.Withheld, 0), (variable.Status, variable.Size));
        Assert.Equal(0, await ScalarAsync("""SELECT count(*) FROM "elsa_engine_recorded_value" WHERE instr(CAST("Payload" AS TEXT), 'secret') > 0"""));
    }

    [Fact]
    public async Task Only_a_read_that_returns_a_payload_is_audited_and_only_for_the_step_that_recorded_it()
    {
        var run = await RunAsync(WithValueRecording(Orders()));
        var value = (await ListAsync(run, "assign"))[0];

        Assert.Null(await run.Values.ReadRecordedValueAsync(Tenant, run.Actor, run.Steps["log"], value.Revision, value.Ordinal, "ada", "request"));
        Assert.Equal(0, await ScalarAsync("""SELECT count(*) FROM "elsa_engine_recorded_value_read" """));

        Assert.Equal("\"paid\""u8.ToArray(), (await ReadAsync(run, value))!.Payload);
        Assert.Equal(1, await ScalarAsync("""SELECT count(*) FROM "elsa_engine_recorded_value_read" WHERE "Subject" = 'ada' AND "Correlation" = 'request'"""));
    }

    [Fact]
    public async Task A_failed_audit_prevents_payload_delivery_and_retry_records_one_read()
    {
        var run = await RunAsync(WithValueRecording(Orders()));
        var value = (await ListAsync(run, "assign"))[0];
        await ExecuteAsync("""
            CREATE TRIGGER reject_read BEFORE INSERT ON elsa_engine_recorded_value_read
            BEGIN SELECT RAISE(ABORT, 'audit refused'); END
            """);

        var failure = await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => ReadAsync(run, value));
        Assert.Contains("audit refused", failure.GetBaseException().Message);
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM elsa_engine_recorded_value_read"));

        await ExecuteAsync("DROP TRIGGER reject_read");
        Assert.Equal("\"paid\""u8.ToArray(), (await ReadAsync(run, value))!.Payload);
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM elsa_engine_recorded_value_read"));
    }

    [Fact]
    public async Task The_same_value_address_in_another_tenant_has_its_own_access_and_expiry()
    {
        var run = await RunAsync(WithValueRecording(Orders()));
        var value = (await ListAsync(run, "assign"))[0];
        var other = EmbeddedActorTenant.Isolate(Tenant, "second");
        Assert.Empty(await run.Values.ListRecordedValuesAsync(other, run.Actor, value.ActivityExecution));
        Assert.Null(await run.Values.ReadRecordedValueAsync(other, run.Actor, value.ActivityExecution,
            value.Revision, value.Ordinal, "ada", "request"));
        Assert.False(await run.Values.EraseRecordedValueAsync(other, run.Actor, value.ActivityExecution, value.Revision, value.Ordinal));

        await ExecuteAsync($"""
            INSERT INTO elsa_engine_recorded_value
                (Tenant, Reference, Revision, Ordinal, Kind, Key, ActivityExecution, RecordedAt, Status, Size, ExpiresAt, Payload)
            SELECT '{other.Tenant}', Reference, Revision, Ordinal, Kind, Key, ActivityExecution, RecordedAt, Status, Size, 1, Payload
            FROM elsa_engine_recorded_value WHERE Revision = {value.Revision} AND Ordinal = {value.Ordinal}
            """);
        Assert.Equal(ActorRecordedValueStatus.Expired,
            Assert.Single(await run.Values.ListRecordedValuesAsync(other, run.Actor, value.ActivityExecution)).Status);
        Assert.Equal(0, await run.Values.ExpireRecordedValuesAsync(Tenant));
        Assert.Equal(1, await run.Values.ExpireRecordedValuesAsync(other));
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM elsa_engine_recorded_value_read"));
        Assert.Equal("\"paid\""u8.ToArray(), (await ReadAsync(run, value))!.Payload);
        Assert.Equal([Tenant.Tenant], await PayloadsAsync("SELECT Tenant FROM elsa_engine_recorded_value_read"));
    }

    [Fact]
    public async Task An_erased_value_loses_its_payload_and_keeps_its_record()
    {
        var run = await RunAsync(WithValueRecording(Orders()));
        var value = (await ListAsync(run, "assign"))[0];

        Assert.True(await run.Values.EraseRecordedValueAsync(Tenant, run.Actor, value.ActivityExecution, value.Revision, value.Ordinal));
        Assert.False(await run.Values.EraseRecordedValueAsync(Tenant, run.Actor, run.Steps["log"], value.Revision, value.Ordinal));

        Assert.Equal(value with { Status = ActorRecordedValueStatus.Erased }, (await ListAsync(run, "assign"))[0]);
        Assert.Equal(["(Erased)", "Variable v-status = \"paid\""], await DescribeAsync(run, "assign"));
    }

    [Fact]
    public async Task A_value_past_its_period_cannot_be_read_and_the_sweep_removes_its_payload()
    {
        var run = await RunAsync(WithValueRecording(Orders()));
        var value = (await ListAsync(run, "assign"))[0];
        await ExecuteAsync($"""UPDATE "elsa_engine_recorded_value" SET "ExpiresAt" = 1 WHERE "Revision" = {value.Revision} AND "Ordinal" = {value.Ordinal}""");

        // Expiry holds from the moment it passes, before a sweep has run.
        Assert.Equal(ActorRecordedValueStatus.Expired, (await ListAsync(run, "assign"))[0].Status);
        Assert.Equal(new ActorRecordedValuePayload(ActorRecordedValueStatus.Expired, null), await ReadAsync(run, value));

        Assert.Equal(1, await run.Values.ExpireRecordedValuesAsync(Tenant));
        Assert.Equal(0, await run.Values.ExpireRecordedValuesAsync(Tenant));
        Assert.Equal(["(Expired)", "Variable v-status = \"paid\""], await DescribeAsync(run, "assign"));
        Assert.Equal(1, await ScalarAsync("""SELECT count(*) FROM "elsa_engine_recorded_value" WHERE "Payload" IS NULL"""));
    }

    [Fact]
    public async Task Retirement_rolls_back_if_audit_cleanup_fails_and_retry_only_deletes_this_tenants_data()
    {
        var run = await RunAsync(WithValueRecording(Orders()));
        var value = (await ListAsync(run, "assign"))[0];
        Assert.NotNull((await ReadAsync(run, value))!.Payload);
        var other = EmbeddedActorTenant.Isolate(Tenant, "second");
        await ExecuteAsync($"""
            INSERT INTO elsa_engine_recorded_value
                (Tenant, Reference, Revision, Ordinal, Kind, Key, ActivityExecution, RecordedAt, Status, Size, ExpiresAt, Payload)
            SELECT '{other.Tenant}', Reference, Revision, Ordinal, Kind, Key, ActivityExecution, RecordedAt, Status, Size, ExpiresAt, Payload
            FROM elsa_engine_recorded_value WHERE Revision = {value.Revision} AND Ordinal = {value.Ordinal};
            CREATE TRIGGER reject_cleanup BEFORE DELETE ON elsa_engine_recorded_value_read
            BEGIN SELECT RAISE(ABORT, 'cleanup refused'); END
            """);
        Assert.NotNull((await run.Values.ReadRecordedValueAsync(other, run.Actor, value.ActivityExecution,
            value.Revision, value.Ordinal, "ada", "other"))!.Payload);

        var policies = _store.RetentionPolicies;
        var change = await policies.TryApplyRetentionPolicyAsync(Tenant, 0, new(Finished: TimeSpan.Zero), long.MaxValue);
        Assert.Equal(ActorRetentionPolicyChangeOutcome.Applied, change.Outcome);
        var error = await Assert.ThrowsAsync<SqliteException>(() => policies.DeleteExpiredAsync(Tenant, run.Type, 1).AsTask());
        Assert.Contains("cleanup refused", error.Message);
        Assert.NotNull(await _store.CreateReads().GetAsync(Tenant, run.Actor));
        Assert.Contains(value, await ListAsync(run, "assign"));
        Assert.Equal(2, await ScalarAsync("SELECT count(*) FROM elsa_engine_recorded_value_read"));

        await ExecuteAsync("DROP TRIGGER reject_cleanup");
        Assert.Equal(1, (await policies.DeleteExpiredAsync(Tenant, run.Type, 1)).Deleted);
        Assert.Null(await _store.CreateReads().GetAsync(Tenant, run.Actor));
        Assert.Equal([other.Tenant], await PayloadsAsync("SELECT Tenant FROM elsa_engine_recorded_value"));
        Assert.Equal([other.Tenant], await PayloadsAsync("SELECT Tenant FROM elsa_engine_recorded_value_read"));
        Assert.Equal(0, (await policies.DeleteExpiredAsync(Tenant, run.Type, 1)).Deleted);
    }

    private sealed record Run(ActorRef Actor, IReadOnlyDictionary<string, string> Steps, IActorRecordedValues Values, WorkflowActor Type);

    private async Task<Run> RunAsync(WorkflowExecutable executable, bool testRun = false, bool hostRecords = true,
        int turnBytes = 1024, int runBytes = 1024)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var services = RegisteredParallelTests.Host.BuildServices();
        var workflow = NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, definition: null,
            activityRegistry: services.GetRequiredService<IActivityRegistry>());
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            UseStructuralJournal = true,
            ValidateGraphOutput = MappedRunTests.GraphOutputOptions().ValidateGraphOutput,
            ValueRecording = hostRecords ? new(turnBytes, runBytes, RetentionDays: 30) : null,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var type = new WorkflowActor([model]);
        await using var owner = _store.CreateHostedService(type, reason => throw new InvalidOperationException(reason));
        await owner.StartAsync(token);
        var reads = _store.CreateReads();
        var start = WorkflowActor.Start(NativeExecutionModel.Start(workflow));
        var ingress = await _store.OpenIngressAsync(token);
        var admitted = await ingress.SendAsync(Tenant, new Target.Start(testRun ? AsTestRun(start) : start), "start", Kinds.Start, cancellationToken: token);
        var actor = Assert.IsType<ActorRef>(admitted.Actor);
        ActorView? view;
        while ((view = await reads.GetAsync(Tenant, actor, token)) is null or { Header.Status: ActorStatus.Running })
        {
            Assert.Null(owner.LastError);
            await Task.Delay(20, token);
        }
        Assert.True(view.Header.Status == ActorStatus.Finished, view.Header.Fault);
        await owner.StopAsync(token);

        var journal = await ((IActorSequencedJournalReads)reads).ReadSequencedJournalAsync(Tenant, actor, 0, null, 100, token);
        var steps = journal!.Items.Select(item => item.Entry is { } entry ? JsonNode.Parse(entry) as JsonObject : null)
            .Where(entry => (int?)entry?["Kind"] == (int)NativeJournalKind.Started)
            .GroupBy(entry => (string)entry!["Node"]!).ToDictionary(step => step.Key, step => (string)step.First()!["Frame"]!);
        return new(actor, steps, (IActorRecordedValues)reads, type);
    }

    private static StartSpec AsTestRun(StartSpec start)
    {
        var header = JsonNode.Parse(start.TypeData!)!.AsObject();
        header["TestStart"] = JsonSerializer.SerializeToNode(new WorkflowTestStart("test", DateTimeOffset.UtcNow.AddHours(1), null, "default",
            "draft", "definition", "orders", "1", "orders-version", "1", "digest", null));
        return start with { TypeData = header.ToJsonString() };
    }

    private static async Task<IReadOnlyList<ActorRecordedValue>> ListAsync(Run run, string step) =>
        await run.Values.ListRecordedValuesAsync(Tenant, run.Actor, run.Steps[step]);

    private static async Task<ActorRecordedValuePayload?> ReadAsync(Run run, ActorRecordedValue value) =>
        await run.Values.ReadRecordedValueAsync(Tenant, run.Actor, value.ActivityExecution, value.Revision, value.Ordinal, "ada", "request");

    private static async Task<string[]> DescribeAsync(Run run, string step)
    {
        var described = new List<string>();
        foreach (var value in await ListAsync(run, step))
        {
            var read = (await ReadAsync(run, value))!;
            described.Add(read.Payload is { } payload ? $"{value.Kind} {value.Key} = {JsonSerializer.Deserialize<JsonElement>(payload).GetRawText()}" : $"({read.Status})");
        }
        return [.. described];
    }

    private async Task<string[]> PayloadsAsync(string sql) => (string[])(await CommandAsync(sql, async command =>
    {
        await using var rows = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await rows.ReadAsync()) values.Add(rows.GetString(0));
        return (object?)values.ToArray();
    }))!;

    private async Task<double> ScalarAsync(string sql) => Convert.ToDouble(await CommandAsync(sql, command => command.ExecuteScalarAsync()));

    private Task ExecuteAsync(string sql) => CommandAsync(sql, async command => (object?)await command.ExecuteNonQueryAsync());

    private async Task<object?> CommandAsync(string sql, Func<SqliteCommand, Task<object?>> run)
    {
        await using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await run(command);
    }
}
