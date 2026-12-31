using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore.Stores;
using Elsa.Activities.Design.Reconciliation.Options;
using Elsa.Activities.Design.Reconciliation.Services;
using Elsa.Events.Core.Contracts;
using Elsa.Primitives.Contracts;
using Elsa.Primitives.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Activities.Design.Persistence.EntityFrameworkCore.Tests;

/// <summary>The only write to a stored activity version: another build of the same version shows it differently.</summary>
public sealed class ActivityDefinitionVersionRefreshTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private ActivitiesDesignSqliteDbContext _db = null!;
    private EfActivityDesignStores _stores = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new(new DbContextOptionsBuilder<ActivitiesDesignSqliteDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _stores = new(_db);
        await ReconcileAsync(_stores, CreateVersion(MessageInput()));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Another_presentation_is_stored_once_and_nothing_else_changes()
    {
        var before = await ReadAsync();
        var token = await TokenAsync();
        var incoming = CreateVersion(MessageInput() with { DisplayName = "Start new workflows", UiHint = "combobox" }, [PaletteFacet("bpmn")]);

        await ReconcileAsync(_stores, incoming);

        var after = await ReadAsync();
        var newToken = await TokenAsync();
        Assert.Contains("Start new workflows", after.InputsSource);
        Assert.Contains("combobox", after.InputsSource);
        Assert.Contains("bpmn", after.DesignFacetsSource);
        Assert.Equal(
            (before.Id, before.DefinitionId, before.Version, before.Hash, before.DescriptorPayloadSource, before.SourceKind, before.SourceId),
            (after.Id, after.DefinitionId, after.Version, after.Hash, after.DescriptorPayloadSource, after.SourceKind, after.SourceId));
        Assert.NotEqual(token, newToken);

        await ReconcileAsync(_stores, incoming);
        Assert.Equal(after.LastModifiedAt, (await ReadAsync()).LastModifiedAt);
        Assert.Equal(newToken, await TokenAsync());
    }

    [Fact]
    public async Task A_row_that_another_host_changed_is_read_again_instead_of_written()
    {
        IActivityDefinitionVersionStore versions = _stores;
        var ours = await versions.GetAsync("ver-Greet-1.0.0");
        var theirs = await versions.GetAsync("ver-Greet-1.0.0");
        Assert.True(await _stores.ExecuteAsync(theirs, CreateVersion(MessageInput() with { DisplayName = "Theirs" })));
        var incoming = CreateVersion(MessageInput() with { DisplayName = "Ours" });

        Assert.False(await _stores.ExecuteAsync(ours, incoming));
        Assert.Equal("Theirs", Assert.Single(ours.Inputs).DisplayName);

        Assert.True(await _stores.ExecuteAsync(ours, incoming));
        Assert.Equal("Ours", Assert.Single((await versions.GetAsync("ver-Greet-1.0.0")).Inputs).DisplayName);
    }

    /// <summary>The refreshed version was added by the same pass, so the context can still track it.</summary>
    [Fact]
    public async Task A_pass_goes_on_after_it_refreshed_a_version_it_added()
    {
        await ReconcileAsync(_stores,
            CreateVersion(MessageInput() with { DisplayName = "One" }, name: "Wave"),
            CreateVersion(MessageInput() with { DisplayName = "Two" }, name: "Wave"),
            CreateVersion(MessageInput(), name: "Wave", version: "2.0.0"),
            CreateVersion(MessageInput(), name: "Bow"));

        IActivityDefinitionVersionStore versions = _stores;
        Assert.Equal("Two", Assert.Single((await versions.GetAsync("ver-Wave-1.0.0")).Inputs).DisplayName);
        Assert.Equal(4, await _db.ActivityDefinitionVersions.CountAsync());
    }

    private Task<ActivityDefinitionVersion> ReadAsync() => _db.ActivityDefinitionVersions.AsNoTracking().SingleAsync();

    private Task<byte[]> TokenAsync() => _db.ActivityDefinitionVersions.Select(row => EF.Property<byte[]>(row, "ConcurrencyToken")).SingleAsync();

    private static ActivityDesignFacet PaletteFacet(string mode) => new("elsa.activity-palette", "1",
        JsonSerializer.SerializeToElement(new { containerModes = new[] { mode } }));

    private static async Task ReconcileAsync(EfActivityDesignStores stores, params IActivityDefinitionVersion[] versions)
    {
        await new ActivityVersionReconciler(
            NullLogger<ActivityVersionReconciler>.Instance,
            new DirectPublisher(versions),
            Microsoft.Extensions.Options.Options.Create(new ActivityVersionReconcilerOptions()),
            stores,
            stores,
            stores,
            stores,
            stores,
            stores,
            new DefaultActivityDefinitionHasher()).Reconcile(CancellationToken.None);
    }

    private static IActivityDefinitionVersion CreateVersion(
        InputDefinition input, IReadOnlyCollection<ActivityDesignFacet>? facets = null, string name = "Greet", string version = "1.0.0")
    {
        var identities = new SequentialIdentityGenerator();
        var definition = new ActivityDefinitionFactory(identities).Create(
            $"Acme.Activities.{name}",
            "Acme",
            description: "same",
            id: $"def-{name}");
        return new ActivityDefinitionVersionFactory(identities, new DefaultActivityDefinitionHasher()).Create(
            definition,
            version,
            "elsa.activity-registry",
            "1",
            "elsa.activity-registry",
            "1",
            JsonSerializer.SerializeToElement(new { type = "Object" }),
            "test",
            "source",
            [input],
            [],
            facets ?? [],
            id: $"ver-{name}-{version}");
    }

    private static InputDefinition MessageInput() =>
        new(
            "message",
            "Message",
            new TypeReference("String"),
            StorageDriverType: null,
            DisplayName: "Message",
            Category: null,
            IsNullable: false);

    private sealed class DirectPublisher(IActivityDefinitionVersion[] versions) : IInlineEventPublisher
    {
        public Task Publish(IEvent @event, CancellationToken cancellationToken = default)
        {
            if (@event is ActivityVersionsReconciling reconciling)
                foreach (var version in versions)
                    reconciling.Versions.Add(version);
            return Task.CompletedTask;
        }
    }

    private sealed class SequentialIdentityGenerator : IIdentityGenerator
    {
        public string Generate() => "generated";
    }
}
