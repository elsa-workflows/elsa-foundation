using Elsa.Activities.Design.Core.Reconciliation;
using Xunit;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>
/// Pins the activity catalog stable id formula. Persisted catalogs and generated activity call facades
/// already hold these ids, so a failure here means the formula changed and stored references would dangle.
/// </summary>
public sealed class ActivityCatalogStableIdsTests
{
    [Theory]
    [InlineData("Elsa.Activities.Primitives.WriteLine", "1.0.0", "Elsa.Activities.Primitives.WriteLine@1.0.0")]
    [InlineData("Elsa.Activities.Http.SendHttpRequest", "2.3.4", "Elsa.Activities.Http.SendHttpRequest@2.3.4")]
    [InlineData("Acme.Activities.Approve", "1.0.0-beta.2", "Acme.Activities.Approve@1.0.0-beta.2")]
    [InlineData("Acme.Activities.Approve", "1.0.0", "Acme.Activities.Approve@1.0.0")]
    [InlineData("Acme.Activities.Approve", "1.0.0+sha.abc", "Acme.Activities.Approve@1.0.0")]
    public void VersionId_IsPinned(string activityTypeKey, string version, string expected) =>
        Assert.Equal(expected, ActivityCatalogStableIds.VersionId(activityTypeKey, version));

    [Theory]
    [InlineData("Elsa.Activities.Primitives.WriteLine", "actdef_1z-i4uMGwHP5orrzu3RNhgZHuulhvuYynQlQ-meX81E")]
    [InlineData("Acme.Activities.Approve", "actdef_v0y0sX_oZsyuBOIVYBwGB3eKFepbiZ9hE0cc_opcGN8")]
    public void DefinitionId_IsPinned(string activityTypeKey, string expected) =>
        Assert.Equal(expected, ActivityCatalogStableIds.DefinitionId(activityTypeKey));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankActivityTypeKey_HasNoId(string activityTypeKey)
    {
        Assert.Null(ActivityCatalogStableIds.DefinitionId(activityTypeKey));
        Assert.Null(ActivityCatalogStableIds.VersionId(activityTypeKey, "1.0.0"));
    }

    [Fact]
    public void InvalidVersion_IsRejected() =>
        Assert.Throws<ArgumentException>(() => ActivityCatalogStableIds.VersionId("Acme.Activities.Approve", "1.0"));
}
