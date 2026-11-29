using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1247 SC-001, SC-002: the JTest corpus's form-files endpoint (<c>http-endpoints.json</c>, unchanged) imports,
/// publishes and answers the <c>http/form-files-tests.json</c> request as Elsa 3 did. The endpoint captures its files
/// into a <c>FormFile[]</c> variable, and a script reads each file through
/// <c>bytesToString(streamToBytes(formFile.openReadStream()))</c>.
/// </summary>
public sealed class HttpFormFilesTests
{
    private const string Xml = """<?xml version="1.0" encoding="UTF-8"?><note><to>Tove</to><from>Jani</from><body>Don't forget me this weekend!</body></note>""";
    private const string Text = "SOME PLAIN TEXT MOCK DATA";

    [Fact]
    public async Task The_imported_form_files_endpoint_lists_the_uploaded_files_with_their_content()
    {
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("http-form-files"))!.AsArray();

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

        using var content = new MultipartFormDataContent();
        content.Add(File(Xml, "application/xml"), "mock-data-xml", "mock-data.xml");
        content.Add(File(Text, "text/plain"), "mock-data-txt", "mock-data.txt");
        using var response = await host.Client.PostAsync("workflows/http/qa/http-endpoints/form-files", content);
        var body = await response.Content.ReadAsStringAsync();

        // The suite's assertions.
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
