using System.Text;
using System.Text.Json;
using Elsa.Activities.Http.Models;
using Elsa.Primitives.Models;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>Spec 1247: HttpEndpoint exposes uploaded files as Files and File, and form fields as ParsedContent.</summary>
public sealed partial class HttpEndpointExecutionTests
{
    private static readonly WorkflowFile Xml = WorkflowFile.FromBytes("mock-data-xml", "mock-data.xml", "application/xml", Encoding.UTF8.GetBytes("<note/>"));
    private static readonly WorkflowFile Text = WorkflowFile.FromBytes("mock-data-txt", "mock-data.txt", "text/plain", Encoding.UTF8.GetBytes("SOME TEXT"));

    [Fact]
    public async Task Upload_SurfacesFilesInOrder_TheFirstAsFile_AndTheFieldsAsParsedContent()
    {
        await using var harness = NewHarness();
        var run = await harness.RunAsync(NewEndpointExecutable("upload", canStartWorkflow: true),
            Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(Upload("upload")), triggerNodeId: NodeId);
        run.AssertWorkflowCompleted();

        var files = await CompletionProjectionAsync(harness, "Files");
        Assert.Equal(["mock-data-xml", "mock-data-txt"], files.EnumerateArray().Select(file => file.GetProperty("name").GetString()));
        var first = files[0];
        Assert.Equal("mock-data.xml", first.GetProperty("fileName").GetString());
        Assert.Equal("application/xml", first.GetProperty("contentType").GetString());
        Assert.Equal(7, first.GetProperty("length").GetInt64());
        Assert.Equal("<note/>", Encoding.UTF8.GetString(Convert.FromBase64String(first.GetProperty("content").GetString()!)));

        var file = await CompletionProjectionAsync(harness, "File");
        Assert.Equal("mock-data-xml", file.GetProperty("name").GetString());

        // The Request output does not repeat the files' bytes.
        var request = await ResultAsync(harness);
        Assert.False(request.TryGetProperty("files", out _));

        var parsed = await ParsedContentAsync(harness);
        Assert.Equal("Bob", parsed.GetProperty("owner").GetString());
        Assert.Equal(["a", "b"], parsed.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
    }

    [Fact]
    public async Task RequestWithoutFiles_HasEmptyFiles_AndNullFile()
    {
        await using var harness = NewHarness();
        var request = new HttpRequestModel("orders", "POST", new Dictionary<string, string[]>(), new Dictionary<string, string[]>(), Body: null);
        var run = await harness.RunAsync(NewEndpointExecutable("orders", canStartWorkflow: true),
            Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(request), triggerNodeId: NodeId);
        run.AssertWorkflowCompleted();

        Assert.Empty((await CompletionProjectionAsync(harness, "Files")).EnumerateArray());
        Assert.Equal(JsonValueKind.Null, (await CompletionProjectionAsync(harness, "File")).ValueKind);
    }

    [Fact]
    public async Task A_multipart_post_without_fields_has_empty_ParsedContent()
    {
        await using var harness = NewHarness();
        var request = new HttpRequestModel("upload", "POST",
            new Dictionary<string, string[]> { ["Content-Type"] = ["multipart/form-data; boundary=x"] },
            new Dictionary<string, string[]>(), Body: null, Files: [Xml]);
        var run = await harness.RunAsync(NewEndpointExecutable("upload", canStartWorkflow: true),
            Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(request), triggerNodeId: NodeId);
        run.AssertWorkflowCompleted();

        var parsed = await ParsedContentAsync(harness);
        Assert.Equal(JsonValueKind.Object, parsed.ValueKind);
        Assert.Empty(parsed.EnumerateObject());
    }

    [Fact]
    public async Task Resume_SurfacesTheUploadedFiles_FromTheResumeInput()
    {
        await using var harness = NewHarness();
        var mid = await harness.RunAsync(NewEndpointExecutable("callbacks/{id}", methods: ["GET"], canStartWorkflow: null), JsonSerializer.SerializeToElement("x"), triggerNodeId: "other");
        Assert.False(CompletedEndpoint(mid));

        var run = await ResumeAsync(harness, Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(Upload("callbacks/42", "GET")));
        run.AssertWorkflowCompleted();

        var files = await CompletionProjectionAsync(harness, "Files");
        Assert.Equal("SOME TEXT", Encoding.UTF8.GetString(Convert.FromBase64String(files[1].GetProperty("content").GetString()!)));
    }

    private static HttpRequestModel Upload(string path, string method = "POST") =>
        new(
            path,
            method,
            new Dictionary<string, string[]> { ["Content-Type"] = ["multipart/form-data; boundary=x"] },
            new Dictionary<string, string[]>(),
            Body: null,
            Form: new Dictionary<string, string[]> { ["owner"] = ["Bob"], ["tags"] = ["a", "b"] },
            Files: [Xml, Text]);
}
