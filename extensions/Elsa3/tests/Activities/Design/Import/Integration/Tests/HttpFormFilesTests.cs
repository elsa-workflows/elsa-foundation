using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1247 SC-001 to SC-004: the JTest corpus's form-files endpoint (<c>http-endpoints.json</c>, unchanged) imports,
/// publishes and answers the <c>http/form-files-tests.json</c> request as Elsa 3 did. The endpoint captures its files
/// into a <c>FormFile[]</c> variable, and a script reads each file through
/// <c>bytesToString(streamToBytes(formFile.openReadStream()))</c>.
/// </summary>
public sealed class HttpFormFilesTests
{
    private const string Xml = """<?xml version="1.0" encoding="UTF-8"?><note><to>Tove</to><from>Jani</from><body>Don't forget me this weekend!</body></note>""";
    private const string Text = "SOME PLAIN TEXT MOCK DATA";
    private const string Endpoint = "workflows/http/qa/http-endpoints/form-files";

    [Fact]
    public async Task The_imported_form_files_endpoint_lists_the_uploaded_files_with_their_content()
    {
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        await ImportAndPublishAsync(host, Collection());

        using var response = await host.Client.PostAsync(Endpoint, Upload());

        // The suite's assertions.
        await AssertListsTheFilesAsync(response);
    }

    [Fact]
    public async Task The_files_survive_a_suspend_and_resume()
    {
        // SC-004: a mid-flow endpoint between the upload and the script suspends the workflow; a second request resumes it,
        // and the script reads the files from the persisted variable. The start is Sync and the workflow waits before it
        // answers, so the host holds the start request until the request deadline and then answers 408 (unlike Elsa 3,
        // which answered when the workflow suspended).
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var collection = Collection();
        var root = collection[0]!["root"]!;
        root["activities"]!.AsArray().Add(JsonNode.Parse("""
            {
              "id": "resume", "nodeId": "resume", "name": "resume", "type": "Elsa.HttpEndpoint", "version": 1,
              "customProperties": { "canStartWorkflow": false, "runAsynchronously": false },
              "path": { "typeName": "String", "expression": { "type": "Literal", "value": "qa/http-endpoints/form-files/read" } },
              "supportedMethods": { "typeName": "List<String>", "expression": { "type": "Object", "value": "[\"GET\"]" } }
            }
            """));
        var connections = root["connections"]!.AsArray();
        var upload = connections.Single(connection => connection!["source"]!["activity"]!.GetValue<string>() == "584f5d7dec284365")!;
        upload["target"]!["activity"] = "resume";
        connections.Add(JsonNode.Parse("""{ "source": { "activity": "resume", "port": "Done" }, "target": { "activity": "663cb5d5e47a8f6c", "port": "In" } }"""));
        await ImportAndPublishAsync(host, collection);

        var started = host.Client.PostAsync(Endpoint, Upload());
        using var resumed = await ResumeAsync(host, started);

        await AssertListsTheFilesAsync(resumed);
        using var start = await started;
        Assert.True(start.StatusCode == HttpStatusCode.RequestTimeout, $"{(int)start.StatusCode}: {await start.Content.ReadAsStringAsync()}");
    }

    /// <summary>Sends the resume request once the started workflow waits at the mid-flow endpoint (404 until then).</summary>
    private static async Task<HttpResponseMessage> ResumeAsync(Elsa3ImportHost host, Task<HttpResponseMessage> started)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var response = await host.Client.GetAsync(Endpoint + "/read");
            if (response.StatusCode != HttpStatusCode.NotFound || DateTime.UtcNow > deadline || started.IsCompleted) return response;
            response.Dispose();
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task The_imported_upload_limits_refuse_an_upload_before_the_workflow_starts()
    {
        // US3 #5: the Elsa 3 limits carry over and are enforced: an XML file under an allowed-extensions list of .txt is 415.
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var collection = Collection();
        var endpoint = collection[0]!["root"]!["activities"]!.AsArray().Single(activity => activity!["id"]!.GetValue<string>() == "584f5d7dec284365")!;
        endpoint["allowedFileExtensions"] = JsonNode.Parse("""{ "typeName": "List<String>", "expression": { "type": "Object", "value": "[\".txt\"]" } }""");
        await ImportAndPublishAsync(host, collection);

        using var response = await host.Client.PostAsync(Endpoint, Upload());
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.UnsupportedMediaType, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("Only the following file extensions are allowed: .txt", JsonNode.Parse(body)!["message"]!.GetValue<string>());
    }

    private static JsonArray Collection() => JsonNode.Parse(Elsa3ImportHost.Collection("http-form-files"))!.AsArray();

    private static async Task ImportAndPublishAsync(Elsa3ImportHost host, JsonArray collection)
    {
        using var uploaded = await host.Send(HttpMethod.Post, "migration/elsa3/reusable-activities/collections", collection);
        uploaded.EnsureSuccessStatusCode();
        var handle = Elsa3ImportHost.Required(JsonNode.Parse(await uploaded.Content.ReadAsStringAsync())!, "collectionHandle");
        var (planId, items) = await host.AnalyzeAsync(handle);
        const string sourceVersionId = "http-form-files-v1";
        await host.SelectAsync(handle, planId, sourceVersionId);
        var applied = await host.ApplyAsync(handle, planId, "import-http-form-files", sourceVersionId);
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());
        var item = Assert.Single(items);
        await host.PublishWorkflowAsync(Elsa3ImportHost.Required(item, "workflowVersionId"));
    }

    private static MultipartFormDataContent Upload() => new()
    {
        { File(Xml, "application/xml"), "mock-data-xml", "mock-data.xml" },
        { File(Text, "text/plain"), "mock-data-txt", "mock-data.txt" }
    };

    private static async Task AssertListsTheFilesAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{(int)response.StatusCode}: {body}");
        var json = JsonNode.Parse(body)!;
        Assert.True(json["count"] is not null, body);
        Assert.Equal(2, json["count"]!.GetValue<int>());
        Assert.Equal("mock-data-xml", json["parsedFormFiles"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(Xml, json["parsedFormFiles"]![0]!["content"]!.GetValue<string>());
        Assert.Equal("mock-data-txt", json["parsedFormFiles"]![1]!["name"]!.GetValue<string>());
        Assert.Equal(Text, json["parsedFormFiles"]![1]!["content"]!.GetValue<string>());
    }

    private static ByteArrayContent File(string text, string contentType)
    {
        var part = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return part;
    }
}
