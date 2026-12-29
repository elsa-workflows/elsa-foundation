using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Resolution;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 1247 D4: an Elsa 3 uploaded-file workflow converts. The HttpEndpoint's files and upload limits carry over, a
/// <c>FormFile[]</c> variable becomes a <c>File</c> array, and reading a file through its stream becomes
/// <c>fileToBytes</c>; any other stream or .NET member use stays refused.
/// </summary>
public sealed class Elsa3FileConversionTests
{
    private static readonly Elsa3Variable FormFiles = new() { Id = "files", Name = "FormFiles", TypeName = "FormFile[]" };

    [Fact]
    public async Task The_files_and_file_outputs_are_captured_and_the_limits_carry_over()
    {
        var endpoint = Endpoint(
            ("files", Captured("files", "FormFile[]")),
            ("file", Captured("first", "FormFile")),
            ("fileSizeLimit", Literal("1024", "Int64")),
            ("allowedFileExtensions", Expression("Object", """[".xml", ".txt"]""", "List<String>")),
            ("blockedFileExtensions", Expression("Object", """[".exe"]""", "List<String>")),
            ("allowedMimeTypes", Expression("Object", """["text/plain"]""", "List<String>")));

        var result = await ConvertAsync(Sequence("root", endpoint), FormFiles, new Elsa3Variable { Id = "first", Name = "First", TypeName = "IFormFile" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "endpoint");
        Assert.Equal("files", Target(node, "Files"));
        Assert.Equal("first", Target(node, "File"));
        Assert.Equal("1024", Text(Input(node, "FileSizeLimit")));
        Assert.Contains(".txt", Text(Input(node, "AllowedFileExtensions")));
        Assert.Contains(".exe", Text(Input(node, "BlockedFileExtensions")));
        Assert.Contains("text/plain", Text(Input(node, "AllowedMimeTypes")));
        var variable = Assert.Single(result.Value.State.Variables, item => item.Name == "FormFiles");
        Assert.Equal(WorkflowFile.Alias, variable.Type.Alias);
        Assert.Equal(CollectionKind.Array, variable.Type.CollectionKind);
    }

    [Theory]
    [InlineData("fileSizeLimit", "2097152", true, true)]
    [InlineData("requestSizeLimit", "5242880", true, true)]
    [InlineData("requestSizeLimit", "1048576", true, false)]
    [InlineData("fileSizeLimit", "524288", true, false)]
    // An endpoint that takes no files keeps its body limit without this warning.
    [InlineData("requestSizeLimit", "5242880", false, false)]
    public async Task A_size_limit_above_the_inline_bound_is_kept_and_warned(string limit, string bytes, bool takesFiles, bool warns)
    {
        var properties = new List<(string, JsonElement)> { (limit, Literal(bytes, "Int64")) };
        if (takesFiles)
            properties.Add(("files", Captured("files", "FormFile[]")));

        var result = await ConvertAsync(Sequence("root", Endpoint([.. properties])), FormFiles);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(warns, result.Diagnostics.Any(diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.UploadAboveInline));
        var key = limit == "fileSizeLimit" ? "FileSizeLimit" : "RequestSizeLimit";
        Assert.Equal(bytes, Text(Input(Node(result.Value!.State, "endpoint"), key)));
    }

    [Theory]
    [InlineData("4194304", "2097152", 1)]
    [InlineData("1048576", "2097152", 1)]
    [InlineData("4194304", "8388608", 2)]
    public async Task A_file_limit_above_the_request_bound_is_warned(string request, string file, int warnings)
    {
        var endpoint = Endpoint(
            ("requestSizeLimit", Literal(request, "Int64")),
            ("fileSizeLimit", Literal(file, "Int64")),
            ("files", Captured("files", "FormFile[]")));

        var result = await ConvertAsync(Sequence("root", endpoint), FormFiles);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(warnings, result.Diagnostics.Count(diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.UploadAboveInline));
    }

    [Fact]
    public async Task A_captured_parsed_content_raises_no_form_post_warning()
    {
        var result = await ConvertAsync(Sequence("root", Endpoint(("parsedContent", Captured("body")))),
            new Elsa3Variable { Id = "body", Name = "body", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code.Contains("FORM-POST", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("streamToBytes(getFormFiles()[0].openReadStream())", "fileToBytes(variables.FormFiles[0])")]
    [InlineData("streamToBase64(getFormFiles()[0].openReadStream())", "bytesToBase64(fileToBytes(variables.FormFiles[0]))")]
    public async Task Reading_a_file_through_its_stream_becomes_fileToBytes(string elsa3, string elsa4)
    {
        var result = await ConvertScriptAsync(elsa3);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(elsa4, Script(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_corpus_loop_converts_with_its_file_reads()
    {
        const string loop = """
            (() => {
                const formFiles = getFormFiles();
                var result = [];
                for (var i = 0; i < formFiles.length; i++) {
                    const formFile = formFiles[i];
                    const bytes = streamToBytes(formFile.openReadStream());
                    const content = bytesToString(bytes);
                    result[i] = { name: formFile.name, content: content };
                }
                return result;
            })()
            """;

        var result = await ConvertScriptAsync(loop);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var script = Script(result);
        Assert.Contains("fileToBytes(formFile)", script, StringComparison.Ordinal);
        Assert.Contains("bytesToString(bytes)", script, StringComparison.Ordinal);
        Assert.DoesNotContain("openReadStream", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_comma_expression_receiver_is_not_rewritten()
    {
        var result = await ConvertScriptAsync("streamToBytes((1, getFormFiles()[0]).openReadStream())");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    [Theory]
    [InlineData("(() => { function fileToBytes(x) { return x; } return streamToBytes(getFormFiles()[0].openReadStream()); })()")]
    [InlineData("(() => { const bytesToBase64 = x => x; return streamToBase64(getFormFiles()[0].openReadStream()); })()")]
    public async Task A_script_declaring_the_rewrite_target_is_ambiguous(string expression)
    {
        var result = await ConvertScriptAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    [Theory]
    [InlineData("(() => { const s = getFormFiles()[0].openReadStream(); return streamToBytes(s); })()")]
    [InlineData("getFormFiles()[0].openReadStream")]
    public async Task Any_other_stream_use_is_refused_as_dotnet_usage(string expression)
    {
        var result = await ConvertScriptAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    [Theory]
    [InlineData("getFirst().name + getFirst().fileName + getFirst().contentType + getFirst().length", true)]
    [InlineData("getFirst().headers", false)]
    [InlineData("getFirst().copyTo(null)", false)]
    [InlineData("(() => { const f = getFirst(); return f.headers; })()", false)]
    [InlineData("(() => { const f = getFirst(); return f.fileName; })()", true)]
    public async Task A_file_keeps_the_members_a_File_value_has(string expression, bool converts)
    {
        var result = await ConvertScriptAsync(expression, new Elsa3Variable { Id = "first", Name = "First", TypeName = "IFormFile" });

        Assert.Equal(converts, result.Succeeded);
        if (!converts)
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>Elsa 3's Liquid knew no members of an uploaded file, so a read of one gave nothing; Elsa 4 gives the member.</summary>
    [Theory]
    [InlineData("{{ Variables.First.fileName }}", true)]
    [InlineData("{% if Variables.First.length > 0 %}acme{% endif %}", true)]
    [InlineData("{% if Variables.First %}acme{% endif %}", false)]
    [InlineData("{{ Variables.Name.size }}", false)]
    public async Task A_member_of_a_file_in_Liquid_converts_with_a_warning(string template, bool warned)
    {
        var result = await ConvertAsync(
            Sequence("root", Endpoint(("file", Captured("first", "FormFile"))), Activity("node", "Elsa.WriteLine", ("text", Expression("Liquid", template)))),
            new Elsa3Variable { Id = "first", Name = "First", TypeName = "FormFile" }, new Elsa3Variable { Id = "name", Name = "Name", TypeName = "String" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(warned ? 1 : 0, result.Diagnostics.Count(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.LiquidFileMember));
    }

    [Theory]
    [InlineData("bytesToString(bytesFromString('a'))")]
    [InlineData("bytesToBase64(bytesFromBase64('YQ=='))")]
    public async Task The_byte_helpers_convert_as_written(string expression)
    {
        var result = await ConvertScriptAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(expression, Script(result), StringComparison.Ordinal);
    }

    private static string Target(ActivityNode node, string output) =>
        ((JsonElement)Assert.Single(node.Outputs, item => item.ReferenceKey == output).Value.Value!).GetProperty("referenceKey").GetString()!;

    private static string Script(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result)
    {
        var argument = Input(Node(result.Value!.State, "node"), "text");
        return (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!.Source;
    }

    private static Elsa3Activity Endpoint(params (string Name, JsonElement Value)[] properties)
    {
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint", [("path", Literal("/upload")), .. properties]);
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        return endpoint;
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertScriptAsync(string expression, params Elsa3Variable[] extra) =>
        ConvertAsync(
            Sequence("root",
                Endpoint(("files", Captured("files", "FormFile[]"))),
                Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", expression)))),
            [FormFiles, .. extra]);

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity root, params Elsa3Variable[] variables) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root, variables: variables));
}
