using System.Text.Json;
using Elsa.Activities.Design.Core.Reconciliation;
using Xunit;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>A file runs on any host that has a compatible build of its activities (#7181, ADR 0101 section 1).</summary>
public sealed class ActivityPinsTests
{
    [Theory]
    [InlineData("4.0.0-preview.5", "4.0.0-preview.9")]
    [InlineData("4.0.0-preview.5", "4.0.0")]
    [InlineData("4.0.0", "4.0.1")]
    [InlineData("4.0.0", "4.3.0+build.7")]
    public void A_pin_moves_to_a_later_installed_version_of_the_same_major(string pinned, string installed)
    {
        var resolution = ActivityPins.MoveToInstalled(Node($"Elsa.WriteLine@{pinned}"), InstalledActivities.Registry(("Elsa.WriteLine", installed)));

        Assert.True(resolution.Changed);
        Assert.Empty(resolution.Unresolved);
        Assert.Equal($"Elsa.WriteLine@{installed.Split('+')[0]}", Pin(resolution.Json));
    }

    [Theory]
    [InlineData("4.1.0", "4.0.0")]
    [InlineData("4.0.0", "4.0.0-preview.9")]
    [InlineData("3.0.0", "4.0.0")]
    public void A_pin_no_installed_version_satisfies_stays_and_is_reported(string pinned, string installed)
    {
        var resolution = ActivityPins.MoveToInstalled(Node($"Elsa.WriteLine@{pinned}"), InstalledActivities.Registry(("Elsa.WriteLine", installed)));

        Assert.False(resolution.Changed);
        Assert.Equal($"Elsa.WriteLine@{pinned}", Pin(resolution.Json));
        var unresolved = Assert.Single(resolution.Unresolved);
        Assert.Equal(("Elsa.WriteLine", pinned), (unresolved.ActivityTypeKey, unresolved.Version));
        Assert.Equal([installed], unresolved.InstalledVersions);
    }

    [Theory]
    [InlineData("Acme.Approval@1.0.0")]
    [InlineData("elsa.intrinsic.finish@1")]
    [InlineData("custom-id")]
    public void An_id_of_another_kind_of_activity_stays_as_it_is(string id)
    {
        var resolution = ActivityPins.MoveToInstalled(Node(id), InstalledActivities.Registry(("Elsa.WriteLine", "4.0.0")));

        Assert.False(resolution.Changed);
        Assert.Empty(resolution.Unresolved);
        Assert.Equal(id, Pin(resolution.Json));
    }

    [Fact]
    public void Pins_at_any_depth_move_and_every_other_value_keeps_its_text()
    {
        const string json = """{"activityVersionId":"Elsa.Sequence@4.0.0","structure":{"activities":[{"ActivityVersionId":"Elsa.WriteLine@4.0.0","n":1.50,"text":"a\u0026b","note":"Elsa.WriteLine@4.0.0"}]},"none":null}""";

        var resolution = ActivityPins.MoveToInstalled(JsonElement.Parse(json), InstalledActivities.Registry(("Elsa.WriteLine", "4.1.0"), ("Elsa.Sequence", "4.2.0")));

        Assert.Equal("""{"activityVersionId":"Elsa.Sequence@4.2.0","structure":{"activities":[{"ActivityVersionId":"Elsa.WriteLine@4.1.0","n":1.50,"text":"a\u0026b","note":"Elsa.WriteLine@4.0.0"}]},"none":null}""",
            resolution.Json.GetRawText());
    }

    /// <summary>A literal can hold a whole workflow, such as the body of a request to Elsa's own API.</summary>
    [Theory]
    [InlineData("inputs")]
    [InlineData("outputs")]
    [InlineData("variables")]
    public void A_value_that_looks_like_an_activity_stays_as_it_is(string member)
    {
        var data = $"\"{member}\":" + """[{"value":{"activityVersionId":"Elsa.WriteLine@4.0.0"}}]""";
        var json = JsonElement.Parse("{" + data + ""","activityVersionId":"Elsa.WriteLine@4.0.0"}""");

        var resolution = ActivityPins.MoveToInstalled(json, InstalledActivities.Registry(("Elsa.WriteLine", "4.1.0")));

        Assert.Equal("{" + data + ""","activityVersionId":"Elsa.WriteLine@4.1.0"}""", resolution.Json.GetRawText());
    }

    /// <summary>The catalog holds no row for such an activity, so a pin must not move to it.</summary>
    [Theory]
    [InlineData("Acme.B@4.2.0", true)]
    [InlineData("Acme.B@4.3.0", false)]
    public void Pins_are_compared_by_their_place_and_not_by_the_order_of_the_members(string pinned, bool met)
    {
        var json = JsonElement.Parse("""{"else":{"activityVersionId":"PINNED"},"then":{"activityVersionId":"Acme.A@4.0.0"}}""".Replace("PINNED", pinned));
        var stored = JsonElement.Parse("""{"then":{"activityVersionId":"Acme.A@4.0.0"},"else":{"activityVersionId":"Acme.B@4.2.0"}}""");

        Assert.Equal(met, ActivityPins.AreMetBy(json, stored));
    }

    [Fact]
    public void An_activity_the_catalog_leaves_out_is_not_used()
    {
        var hidden = InstalledActivities.Registration("Elsa.WriteLine", "4.1.0", discoverable: false);

        var resolution = ActivityPins.MoveToInstalled(Node("Elsa.WriteLine@4.0.0"), new ActivityRegistry([hidden]));

        Assert.Equal("Elsa.WriteLine@4.0.0", Pin(resolution.Json));
    }

    [Fact]
    public void A_host_without_registered_activities_changes_nothing() =>
        Assert.False(ActivityPins.MoveToInstalled(Node("Elsa.WriteLine@4.0.0"), registry: null).Changed);

    private static JsonElement Node(string id) => JsonSerializer.SerializeToElement(new { activityVersionId = id });

    private static string? Pin(JsonElement node) => node.GetProperty("activityVersionId").GetString();
}
