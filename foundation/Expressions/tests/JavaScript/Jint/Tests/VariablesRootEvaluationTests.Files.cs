using System.Text.Json;
using Xunit;

namespace Elsa.Expressions.JavaScript.Jint.Tests;

/// <summary>Spec 1247 D3: an input expression reads a file list's bytes through fileToBytes, as the converted corpus loop does.</summary>
public sealed partial class VariablesRootEvaluationTests
{
    [Fact]
    public async Task An_input_expression_reads_each_files_bytes_and_sees_no_content()
    {
        const string files = """[{"name":"a","fileName":"a.txt","contentType":"text/plain","length":1,"content":"QQ=="},{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1,"content":"Qg=="}]""";
        var result = await EvaluateAsync(
            """
            (function () {
                const formFiles = variables.FormFiles;
                var result = [];
                for (var i = 0; i < formFiles.length; i++) {
                    const formFile = formFiles[i];
                    const bytes = fileToBytes(formFile);
                    result[i] = { name: formFile.name, content: bytesToString(bytes), hidden: formFile.content === undefined };
                }
                return result;
            })()
            """,
            pinned: new() { ["FormFiles"] = JsonSerializer.Deserialize<JsonElement>(files) });

        Assert.Equal("""[{"name":"a","content":"A","hidden":true},{"name":"b","content":"B","hidden":true}]""", result.GetRawText());
    }
}
