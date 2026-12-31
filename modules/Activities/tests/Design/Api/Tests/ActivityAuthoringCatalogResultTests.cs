using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Design.Api.Tests;

/// <summary>#6707: a client that reads an activity's whole result (<c>$result</c>) needs the type that publication pins for it.</summary>
public sealed class ActivityAuthoringCatalogResultTests
{
    // An object result is pinned as Any (spec 1228 FR-018).
    [Fact]
    public async Task An_object_result_is_shown_as_Any() =>
        Assert.Equal(new ActivityTypeReferenceView("Any", "Single"), await ResultAsync<ResultActivity<object?>>());

    [Fact]
    public async Task A_list_result_is_shown_with_its_element() =>
        Assert.Equal(new ActivityTypeReferenceView("Int32", "List"), await ResultAsync<ResultActivity<List<int>>>());

    [Fact]
    public async Task An_activity_without_a_result_shows_none() => Assert.Null(await ResultAsync<NoResultActivity>());

    [Fact]
    public async Task An_activity_that_is_not_installed_shows_none() => Assert.Null(await ResultAsync(registry: null));

    private const string Key = "Tests.Result";

    [Activity(Key), Version("1.0.0")]
    private sealed class ResultActivity<T> : Activity<T>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    [Activity(Key), Version("1.0.0")]
    private sealed class NoResultActivity : IActivity
    {
        public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    private static async Task<ActivityTypeReferenceView?> ResultAsync<TActivity>() where TActivity : class, IActivityImplementation
    {
        await using var services = new ServiceCollection().AddActivity<TActivity>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        return await ResultAsync(scope.ServiceProvider.GetRequiredService<IActivityRegistry>());
    }

    private static async Task<ActivityTypeReferenceView?> ResultAsync(IActivityRegistry? registry)
    {
        var definition = new ActivityDefinition { Id = "definition", ActivityTypeKey = Key, Category = "Tests", DisplayName = "Result" };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id) { Id = "version", ConsumerKey = ActivityRegistry.CatalogConsumer };
        var view = await CatalogReaderFixture.ListAsync([definition], [version], activityRegistry: registry, includeUnavailable: true);
        return Assert.Single(view.Activities, activity => activity.ActivityVersionId == version.Id).Result;
    }
}
