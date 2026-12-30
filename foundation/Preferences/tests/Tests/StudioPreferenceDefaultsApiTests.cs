using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Elsa.Studio.Preferences.Tests.Support;
using Xunit;

namespace Elsa.Studio.Preferences.Tests;

public sealed class StudioPreferenceDefaultsApiTests
{
    private const string Route = "/_elsa/studio/preferences/workflow-starters/default";
    private const string HideHttp = """{"schemaVersion":1,"value":{"hidden":["http"]}}""";

    [Fact]
    public async Task A_default_saved_by_an_administrator_is_read_by_every_user()
    {
        await using var host = await StudioPreferencesCanaryHost.StartMigratedAsync();
        using var nothingSaved = await host.Client.SendAsync(Request(HttpMethod.Get, "read", "grace"));
        await AssertNothingStoredAsync(nothingSaved);

        using var saved = await host.Client.SendAsync(Request(HttpMethod.Put, "manage-defaults", "ada", HideHttp));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var read = await host.Client.SendAsync(Request(HttpMethod.Get, "read", "grace"));
        var document = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("http", Assert.Single(document.GetProperty("value").GetProperty("hidden").EnumerateArray()).GetString());

        using var personal = await host.Client.SendAsync(Request(HttpMethod.Get, "read", "ada", route: "/_elsa/studio/preferences/workflow-starters"));
        await AssertNothingStoredAsync(personal);
    }

    private static async Task AssertNothingStoredAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("null", await response.Content.ReadAsStringAsync());
        Assert.Null(response.Headers.ETag);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("read", HttpStatusCode.Forbidden)]
    [InlineData("write", HttpStatusCode.Forbidden)]
    [InlineData("wildcard", HttpStatusCode.OK)]
    public async Task Changing_a_default_needs_the_defaults_permission(string? identity, HttpStatusCode expected)
    {
        await using var host = await StudioPreferencesCanaryHost.StartMigratedAsync();
        using var response = await host.Client.SendAsync(Request(HttpMethod.Put, identity, "ada", HideHttp));
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"hidden":[]}""", HttpStatusCode.OK)]
    [InlineData("""{}""", HttpStatusCode.UnprocessableEntity)]
    [InlineData("""{"hidden":"http"}""", HttpStatusCode.UnprocessableEntity)]
    [InlineData("""{"hidden":[1]}""", HttpStatusCode.UnprocessableEntity)]
    [InlineData("""{"hidden":[" "]}""", HttpStatusCode.UnprocessableEntity)]
    [InlineData("""{"hidden":[],"extra":true}""", HttpStatusCode.UnprocessableEntity)]
    public async Task Hidden_starters_are_a_list_of_ids(string value, HttpStatusCode expected)
    {
        await using var host = await StudioPreferencesCanaryHost.StartMigratedAsync();
        using var response = await host.Client.SendAsync(Request(HttpMethod.Put, "manage-defaults", "ada", $$"""{"schemaVersion":1,"value":{{value}}}"""));
        Assert.Equal(expected, response.StatusCode);
    }

    private static HttpRequestMessage Request(HttpMethod method, string? identity, string subject, string? body = null, string route = Route)
    {
        var request = new HttpRequestMessage(method, route);
        if (identity is not null)
            request.Headers.Add(StudioPreferencesCanaryHost.IdentityHeader, identity);
        request.Headers.Add(StudioPreferencesCanaryHost.SubjectHeader, subject);
        request.Headers.Add("X-Elsa-Studio-Host-Id", StudioPreferencesCanaryHost.HostId);
        if (body is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", "*");
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        return request;
    }
}
