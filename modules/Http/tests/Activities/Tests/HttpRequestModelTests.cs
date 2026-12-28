using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpRequestModelTests
{
    [Fact]
    public void A_form_stays_off_the_wire_when_empty_and_its_names_keep_their_case()
    {
        var plain = new HttpRequestModel("orders", "POST", new Dictionary<string, string[]>(), new Dictionary<string, string[]>(), "{}");
        var json = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(plain);
        Assert.False(json.TryGetProperty("form", out _));

        var form = new HttpRequestModel("orders", "POST", new Dictionary<string, string[]>(), new Dictionary<string, string[]>(), null,
            Form: new Dictionary<string, string[]> { ["Owner"] = ["Bob"] });
        Assert.True(form.Form!.ContainsKey("Owner"));
        Assert.False(form.Form.ContainsKey("owner"));
        var round = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(form)
            .Deserialize<HttpRequestModel>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        Assert.Equal("Bob", round.Form!["Owner"][0]);
    }

    [Fact]
    public void Wire_model_snapshots_mutable_collections()
    {
        var headerValues = new[] { "before" };
        var headers = new Dictionary<string, string[]> { ["X-Test"] = headerValues };
        var query = new Dictionary<string, string[]> { ["q"] = ["one"] };
        var routeData = new Dictionary<string, string> { ["id"] = "42" };

        var request = new HttpRequestModel("orders/42", "GET", headers, query, null, routeData);
        headers["X-Test"] = ["replaced"];
        headerValues[0] = "mutated";
        query["q"][0] = "mutated";
        routeData["id"] = "99";

        Assert.Equal("before", request.Headers["X-Test"][0]);
        Assert.Equal("one", request.Query["q"][0]);
        Assert.Equal("42", request.RouteData["id"]);
        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<string, IReadOnlyList<string>>)request.Headers)["new"] = ["value"]);
    }
}
