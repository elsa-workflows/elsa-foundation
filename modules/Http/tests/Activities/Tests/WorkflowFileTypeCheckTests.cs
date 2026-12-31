using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>
/// Spec 1247 D3: what a script sees of a file (no <c>content</c>) is no File. A step writing it to a File variable is
/// checked by reading it through the File type's conversion contract, as the variable validator does.
/// </summary>
public sealed class WorkflowFileTypeCheckTests
{
    [Fact]
    public void The_projected_shape_fails_the_File_conversion_contract()
    {
        var projected = JsonDocument.Parse("""{"name":"doc","fileName":"note.txt","contentType":"text/plain","length":2}""").RootElement;

        Assert.ThrowsAny<JsonException>(() => JsonConversionContract.For(typeof(WorkflowFile)).Read(projected, typeof(WorkflowFile), _ => { }));
    }

    [Fact]
    public void The_stored_shape_reads_as_a_File()
    {
        var stored = JsonDocument.Parse("""{"name":"doc","fileName":"note.txt","contentType":"text/plain","length":2,"content":"aGk="}""").RootElement;

        var file = Assert.IsType<WorkflowFile>(JsonConversionContract.For(typeof(WorkflowFile)).Read(stored, typeof(WorkflowFile), _ => { }));
        Assert.Equal("aGk=", file.Content);
    }
}
