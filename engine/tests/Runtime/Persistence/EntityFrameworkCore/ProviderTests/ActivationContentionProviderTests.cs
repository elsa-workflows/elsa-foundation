using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class ActivationContentionPostgreSqlTests(RuntimeBookmarksPostgreSqlFixture fixture)
{
    [SkippableFact]
    public Task PostgreSql_hosts_that_publish_at_the_same_moment_all_get_an_answer() =>
        ActivationContention.RunAsync(fixture, connection =>
            new RuntimePostgreSqlDbContext(new DbContextOptionsBuilder<RuntimePostgreSqlDbContext>().UseNpgsql(connection).Options));
}

[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class ActivationContentionSqlServerTests(RuntimeBookmarksSqlServerFixture fixture)
{
    [SkippableFact]
    public Task SqlServer_hosts_that_publish_at_the_same_moment_all_get_an_answer() =>
        ActivationContention.RunAsync(fixture, connection =>
            new RuntimeSqlServerDbContext(new DbContextOptionsBuilder<RuntimeSqlServerDbContext>().UseSqlServer(connection).Options));
}

[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class ActivationContentionMySqlTests(RuntimeBookmarksMySqlFixture fixture)
{
    [SkippableFact]
    public Task MySql_hosts_that_publish_at_the_same_moment_all_get_an_answer() =>
        ActivationContention.RunAsync(fixture, connection =>
            new RuntimeMySqlDbContext(new DbContextOptionsBuilder<RuntimeMySqlDbContext>().UseMySQL(connection).Options));
}

/// <summary>
/// Hosts of one app start together and each activates the workflows it was built with. One of them gets a workflow's slot
/// and the others are told that they lost it. None may give up because the database kept rolling it back for another.
/// </summary>
internal static class ActivationContention
{
    // Enough hosts and rounds that the test fails on MySQL when the switch retries without a wait.
    private const int Hosts = 8;
    private const int Rounds = 12;
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync(RuntimeBookmarksProviderFixture fixture, Func<string, RuntimeDbContext> open)
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "The native provider is unavailable.");
        var database = await fixture.CreateEmptyDatabaseAsync("activation_contention");
        await using var owner = open(database);
        try
        {
            await owner.Database.MigrateAsync();
            var access = new AdmissionAccess();
            for (var round = 0; round < Rounds; round++)
            {
                // Each host activates two workflows, one after the other, so the host that gets the first one is ahead of the
                // others on the second. In some rounds every host also starts a little after the one before it. Both make a
                // host read while another one writes.
                var lead = TimeSpan.FromMilliseconds(round % 3 * 5);
                var identities = new[] { "first", "second" }.Select(name => new WorkflowExecutableIdentity(
                    $"artifact-{name}-{round}", $"{name}-{round}", "v1", "1", $"hash-{name}-{round}")).ToArray();
                foreach (var identity in identities)
                    await new EfWorkflowExecutableStore(owner, access).SaveAsync(Executable(identity));
                var contexts = Enumerable.Range(0, Hosts).Select(_ => open(database)).ToArray();
                try
                {
                    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var hosts = new List<Task<WorkflowActivationTransition[]>>();
                    foreach (var (context, host) in contexts.Select((context, host) => (context, host)))
                    {
                        var references = new EfWorkflowExecutableSourceReferenceStore(context, access, new AdmissionCodec(), TimeProvider.System);
                        var bindings = new EfWorkflowTriggerBindingStore(context, access);
                        var schedules = new EfRecurringTriggerScheduleStore(context, access, new AdmissionCodec());
                        var activationSwitch = new EfWorkflowActivationSwitch(new EfWorkflowActivationAuthority(context, access), bindings,
                            references, access, TimeProvider.System, schedules);
                        var requests = new List<WorkflowActivationSlotRequest>();
                        foreach (var identity in identities)
                        {
                            var activation = $"{identity.DefinitionId}-host-{host}";
                            await references.SaveAsync(new(WorkflowActivationReferenceIdentity.Create(activation), identity.ArtifactId, "definition",
                                identity.DefinitionId, identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId,
                                identity.ArtifactVersion, Now, Now, WorkflowExecutableReferenceScope.Published, ActivationId: activation,
                                SlotId: WorkflowActivationSlotIdentity.Create(identity.DefinitionId, "default")));
                            await bindings.PrepareActivationAsync(activation, []);
                            await schedules.PrepareActivationAsync(activation, []);
                            requests.Add(new(identity.DefinitionId, "default", activation, WorkflowActivationSource.Publishing, 0, Now));
                        }
                        hosts.Add(Task.Run(async () =>
                        {
                            await start.Task;
                            await Task.Delay(lead * host);
                            var transitions = new List<WorkflowActivationTransition>();
                            foreach (var request in requests)
                                transitions.Add(await activationSwitch.TryActivateAsync(request));
                            return transitions.ToArray();
                        }));
                    }

                    start.SetResult();
                    var answers = await Task.WhenAll(hosts);
                    for (var workflow = 0; workflow < identities.Length; workflow++)
                    {
                        var transitions = answers.Select(answer => answer[workflow]).ToArray();
                        var winner = Assert.Single(transitions, transition => transition.Succeeded);
                        Assert.All(transitions.Where(transition => !transition.Succeeded), transition =>
                            Assert.Equal((WorkflowActivationConflict.RevisionMismatch, winner.Slot.ActiveActivationId),
                                (transition.Conflict, transition.Slot.ActiveActivationId)));
                    }
                }
                finally
                {
                    foreach (var context in contexts) await context.DisposeAsync();
                }
            }
        }
        finally { await owner.Database.EnsureDeletedAsync(); }
    }

    private static WorkflowExecutable Executable(WorkflowExecutableIdentity identity) => new(identity,
        new ExecutableNode("node", "authored", "test/activity", "1.0.0",
            new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
        Now, new Dictionary<string, string>(),
        incidentStrategy: IncidentStrategyBuiltIns.FaultReference);
}
