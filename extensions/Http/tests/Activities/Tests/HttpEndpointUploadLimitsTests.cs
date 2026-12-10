using System.Text;
using Elsa.Activities.Http.Activities;
using Elsa.Http.Core;
using Elsa.Primitives.Models;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>Spec 1247: upload limits ride the binding metadata and merge fail-closed for resume-only matches.</summary>
public sealed class HttpEndpointUploadLimitsTests
{
    private static readonly WorkflowFile Pdf = WorkflowFile.FromBytes("doc", "a.PDF", "application/pdf", Encoding.UTF8.GetBytes("12345"));

    [Fact]
    public void Options_RoundTripTheLimits_ThroughMetadata()
    {
        var options = new HttpEndpointStimulusOptions(RequestSizeLimit: 100, ResponseMode: ResponseMode.Sync,
            Upload: HttpEndpointUploadLimits.From(10, [".pdf"], [".exe", ".bat"], ["application/pdf"]));

        var read = HttpEndpointStimulusOptions.FromMetadata(options.ToMetadata());

        Assert.Equal(options, read);
    }

    [Fact]
    public void Options_WithoutLimits_WriteNoUploadKeys_AndReadBackWithoutUpload()
    {
        var options = new HttpEndpointStimulusOptions(ResponseMode: ResponseMode.Sync);

        var metadata = options.ToMetadata();

        Assert.DoesNotContain(metadata.Keys, key => key.Contains("File", StringComparison.Ordinal) || key.Contains("Mime", StringComparison.Ordinal));
        Assert.Null(HttpEndpointStimulusOptions.FromMetadata(metadata).Upload);
    }

    [Fact]
    public void ResumeMerge_RequiresEveryBookmarksLimits()
    {
        var lax = new HttpEndpointStimulusOptions(Upload: HttpEndpointUploadLimits.From(null, [".pdf"], null, null)).ToMetadata();
        var strict = new HttpEndpointStimulusOptions(Upload: HttpEndpointUploadLimits.From(4, null, null, null)).ToMetadata();

        var merged = HttpEndpointStimulusOptions.MergeForResume([lax, strict]);

        Assert.Equal(413, merged.CheckUploads([Pdf])!.StatusCode);
        Assert.Null(HttpEndpointStimulusOptions.MergeForResume([lax]).CheckUploads([Pdf]));
    }

    [Fact]
    public void Extensions_CompareWithoutCase_AndNoFilesPassEveryLimit()
    {
        var limits = HttpEndpointUploadLimits.From(1, [".pdf"], null, ["APPLICATION/PDF"]);

        Assert.Null(limits.Check([]));
        Assert.Null(HttpEndpointUploadLimits.From(null, [".pdf"], null, ["APPLICATION/PDF"]).Check([Pdf]));
        Assert.Equal(413, limits.Check([Pdf])!.StatusCode);
    }

    [Fact]
    public void File_FromBytes_DropsTheDirectory_AndDefaultsTheContentType()
    {
        var file = WorkflowFile.FromBytes("f", @"C:\x\y\a.txt", null, []);

        Assert.Equal("a.txt", file.FileName);
        Assert.Equal(WorkflowFile.DefaultContentType, file.ContentType);
        Assert.Equal(0, file.Length);
        Assert.Equal(string.Empty, file.Content);
    }
}
