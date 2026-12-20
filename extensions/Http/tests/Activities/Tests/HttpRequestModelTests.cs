using System.Text.Json;
using Elsa.Activities.Http.Models;
using Elsa.Activities.Runtime.Core.Models;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpRequestModelTests
{
    // Spec 1247 D5: form fields keep their case, and a request without form content serializes as before.
    [Fact]
    public void Form_and_files_stay_off_the_wire_when_empty_and_form_names_keep_their_case()
    {
        var plain = new HttpRequestModel("orders", "POST", new Dictionary<string, string[]>(), new Dictionary<string, string[]>(), "{}");
        var json = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(plain);
        Assert.False(json.TryGetProperty("form", out _));
        Assert.False(json.TryGetProperty("files", out _));

        var form = new HttpRequestModel("orders", "POST", new Dictionary<string, string[]>(), new Dictionary<string, string[]>(), null,
            Form: new Dictionary<string, string[]> { ["Owner"] = ["Bob"] },
            Files: [Elsa.Primitives.Models.WorkflowFile.FromBytes("f", "a.txt", "text/plain", [65])]);
        Assert.True(form.Form!.ContainsKey("Owner"));
        Assert.False(form.Form.ContainsKey("owner"));
        var round = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(form)
            .Deserialize<HttpRequestModel>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        Assert.Equal("Bob", round.Form!["Owner"][0]);
        Assert.Equal("QQ==", Assert.Single(round.Files!).Content);
    }

    [Fact]
    public void Wire_model_snapshots_mutable_collections_and_is_a_valid_typed_trigger()
    {
        var headerValues = new[] { "before" };
        var headers = new Dictionary<string, string[]> { ["X-Test"] = headerValues };
        var query = new Dictionary<string, string[]> { ["q"] = ["one"] };
        var routeData = new Dictionary<string, string> { ["id"] = "42" };

        var request = new HttpRequestModel("orders/42", "GET", headers, query, null, routeData);
        var registration = new ActivityTriggerRegistration<HttpRequestModel>("resume", "HttpEndpoint", "hash");
        headers["X-Test"] = ["replaced"];
        headerValues[0] = "mutated";
        query["q"][0] = "mutated";
        routeData["id"] = "99";

        Assert.Equal("before", request.Headers["X-Test"][0]);
        Assert.Equal("one", request.Query["q"][0]);
        Assert.Equal("42", request.RouteData["id"]);
        Assert.Contains(nameof(HttpRequestModel), registration.PayloadType.Alias, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<string, IReadOnlyList<string>>)request.Headers)["new"] = ["value"]);
    }

    [Fact]
    public void Files_are_kept_out_of_the_shape_an_author_selects_from_and_the_form_is_not()
    {
        // #6954: the endpoint gives the files as its Files result and leaves them off its Request. The form is offered.
        Assert.True(typeof(HttpRequestModel).GetProperty(nameof(HttpRequestModel.Files))!.IsDefined(typeof(Elsa.Serialization.Core.JsonShapeIgnoreAttribute), inherit: true));
        Assert.False(typeof(HttpRequestModel).GetProperty(nameof(HttpRequestModel.Form))!.IsDefined(typeof(Elsa.Serialization.Core.JsonShapeIgnoreAttribute), inherit: true));
    }
}
