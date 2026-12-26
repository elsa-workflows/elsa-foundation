using System.Text;
using System.Text.Json;
using Elsa.Primitives.Models;
using Xunit;

namespace Elsa.Primitives.Tests.Models;

/// <summary>Spec 1247 D1: the File kind's stored shape, its alias and its factory.</summary>
public sealed class WorkflowFileTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void A_file_has_the_alias_File_and_its_stored_shape()
    {
        var file = WorkflowFile.FromBytes("doc", "dir/note.txt", "text/plain", Encoding.UTF8.GetBytes("hi"));

        Assert.Equal("File", TypeAliasConvention.CanonicalAlias(typeof(WorkflowFile)));
        Assert.Equal("""{"name":"doc","fileName":"note.txt","contentType":"text/plain","length":2,"content":"aGk="}""", JsonSerializer.Serialize(file, Web));
        Assert.Equal("hi", Encoding.UTF8.GetString(file.GetBytes()));
    }

    [Fact]
    public void What_a_script_sees_is_no_file()
    {
        // A script sees a file without its content (spec 1247 D3): written back as is, it is not a File.
        Assert.ThrowsAny<JsonException>(() =>
            JsonSerializer.Deserialize<WorkflowFile>("""{"name":"doc","fileName":"note.txt","contentType":"text/plain","length":2}""", Web));
    }
}
