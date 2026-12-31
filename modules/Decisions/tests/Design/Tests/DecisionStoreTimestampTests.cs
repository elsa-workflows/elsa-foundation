using Microsoft.Extensions.Time.Testing;

namespace Elsa.Decisions.Design.Tests;

public sealed class DecisionStoreTimestampTests
{
    [Fact]
    public async Task Publishing_dates_the_version_and_asset_together_and_replay_preserves_that_time()
    {
        var clock = new FakeTimeProvider();
        await using var fixture = await Fixture.Create(clock: clock);
        var service = fixture.Service;
        var caller = fixture.Caller;
        var asset = await service.SaveAsync(caller, null, new("create", "Approval", Fixture.Xml));
        clock.Advance(TimeSpan.FromHours(1));
        var publishedAt = clock.GetUtcNow();
        clock.AutoAdvanceAmount = TimeSpan.FromSeconds(1);

        var version = await service.PublishAsync(caller, asset.Id, new("publish", asset.Revision));
        var published = await service.GetAsync(caller, asset.Id);
        Assert.Equal(publishedAt, version.PublishedAt);
        Assert.Equal(publishedAt, published.UpdatedAt);

        clock.Advance(TimeSpan.FromDays(1));
        var replay = await service.PublishAsync(caller, asset.Id, new("publish", asset.Revision));
        Assert.Equal(publishedAt, replay.PublishedAt);

        clock.AutoAdvanceAmount = TimeSpan.Zero;
        var unpublishedAt = clock.GetUtcNow();
        await service.UnpublishAsync(caller, asset.Id, new("unpublish", published.Revision));
        var unpublished = await service.GetAsync(caller, asset.Id);
        Assert.Equal(unpublishedAt, unpublished.UpdatedAt);
    }

    [Fact]
    public async Task Editing_recycling_and_restoring_preserve_the_original_creation_time()
    {
        var clock = new FakeTimeProvider();
        await using var fixture = await Fixture.Create(clock: clock);
        var service = fixture.Service;
        var caller = fixture.Caller;
        var createdAt = clock.GetUtcNow();
        var asset = await service.SaveAsync(caller, null, new("create", "Approval", Fixture.Xml));
        Assert.Equal(createdAt, asset.CreatedAt);
        Assert.Equal(createdAt, asset.UpdatedAt);

        clock.Advance(TimeSpan.FromHours(1));
        var edited = await service.SaveAsync(caller, asset.Id, new("edit", "Edited", Fixture.Xml, ExpectedRevision: asset.Revision));
        Assert.Equal(clock.GetUtcNow(), edited.UpdatedAt);

        clock.Advance(TimeSpan.FromHours(1));
        await service.RecycleAsync(caller, asset.Id, new("recycle", edited.Revision));
        var recycled = Assert.Single(await service.RecycleBinAsync(caller));
        Assert.Equal(clock.GetUtcNow(), recycled.DeletedAt);
        Assert.Equal(recycled.DeletedAt, recycled.UpdatedAt);

        clock.Advance(TimeSpan.FromHours(1));
        await service.RestoreAsync(caller, asset.Id, new("restore", recycled.Revision));
        var restored = await service.GetAsync(caller, asset.Id);
        Assert.Null(restored.DeletedAt);
        Assert.Equal(createdAt, restored.CreatedAt);
        Assert.Equal(clock.GetUtcNow(), restored.UpdatedAt);
    }

    [Fact]
    public async Task Editing_a_saved_case_only_advances_its_update_time()
    {
        var clock = new FakeTimeProvider();
        await using var fixture = await Fixture.Create(clock: clock);
        var service = fixture.Service;
        var caller = fixture.Caller;
        var asset = await service.SaveAsync(caller, null, new("create", "Approval", Fixture.Xml));
        clock.Advance(TimeSpan.FromHours(1));
        var createdAt = clock.GetUtcNow();
        var saved = await service.SaveCaseAsync(caller, asset.Id, null,
            new("save", "Boundary", Fixture.Input("950"), "Success", Fixture.Expected("Automatic")));
        Assert.Equal(createdAt, saved.CreatedAt);
        Assert.Equal(createdAt, saved.UpdatedAt);

        clock.Advance(TimeSpan.FromDays(1));
        var edited = await service.SaveCaseAsync(caller, asset.Id, saved.Id,
            new("edit", "Above boundary", Fixture.Input("1100"), "Success", Fixture.Expected("Manager"), saved.Revision));
        Assert.Equal(createdAt, edited.CreatedAt);
        Assert.Equal(clock.GetUtcNow(), edited.UpdatedAt);
    }
}
