using System.Text.Json;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Jint.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Expressions.JavaScript.Jint.Tests;

/// <summary>
/// Spec 1247 D3: a script sees a file without its <c>content</c>, reads its bytes only through <c>fileToBytes</c>, keeps
/// the stored bytes when it writes a file back, and cannot create one.
/// </summary>
public sealed class ScriptFileProjectionTests
{
    // "héllo" in UTF-8, Base64.
    private const string File = """{"name":"doc","fileName":"note.txt","contentType":"text/plain","length":6,"content":"aMOpbGxv"}""";
    private const string Files = "[" + File + "," + """{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1,"content":"Qg=="}""" + "]";

    [Fact]
    public async Task A_script_sees_a_file_without_its_content()
    {
        var (session, result) = await RunAsync("return [Object.keys(variables.upload).join(','), variables.upload.content === undefined, variables.upload.length];");

        Assert.Equal("""["name,fileName,contentType,length",true,6]""", result!.Value.GetRawText());
        Assert.Empty(session.Writes);
    }

    [Fact]
    public async Task FileToBytes_reads_the_stored_bytes()
    {
        var (_, result) = await RunAsync("return bytesToString(fileToBytes(variables.upload));");

        Assert.Equal("héllo", result!.Value.GetString());
    }

    [Theory]
    [InlineData("variables.copy = variables.upload; return 1;")]
    [InlineData("variables.copy = { item: variables.upload }; return 1;")]
    public async Task A_file_written_elsewhere_keeps_its_content(string source)
    {
        var (session, _) = await RunAsync(source);

        Assert.Contains("\"content\":\"aMOpbGxv\"", Assert.Single(session.Writes).Value!.Value.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_changed_by_the_script_keeps_its_content()
    {
        var (session, _) = await RunAsync("variables.upload.name = 'renamed'; return 1;");

        var written = Assert.Single(session.Writes).Value!.Value;
        Assert.Equal("renamed", written.GetProperty("name").GetString());
        Assert.Equal("aMOpbGxv", written.GetProperty("content").GetString());
    }

    [Fact]
    public async Task A_changed_file_inside_a_list_keeps_its_content()
    {
        var (session, _) = await RunAsync("variables.files[1].name = 'x'; variables.files.push(variables.files[0]); return 1;", variable: "files", value: Files);

        var written = Assert.Single(session.Writes).Value!.Value;
        Assert.Equal(3, written.GetArrayLength());
        Assert.Equal("Qg==", written[1].GetProperty("content").GetString());
        Assert.Equal("aMOpbGxv", written[2].GetProperty("content").GetString());
    }

    [Theory]
    // A changed file must stay a file: otherwise its bytes would leave as plain JSON a later script could read.
    [InlineData("variables.upload.name = undefined; return 1;")]
    [InlineData("variables.upload.length = 1 / 0; return 1;")]
    [InlineData("variables.copy = [variables.upload]; variables.copy[0].fileName = undefined; return 1;")]
    [InlineData("variables.upload.tag = 'x'; return 1;")]
    [InlineData("const f = variables.upload; delete f.name; variables.copy = f; return 1;")]
    [InlineData("variables.upload.length = '6'; return 1;")]
    public async Task A_change_that_leaves_a_file_without_its_shape_fails(string source)
    {
        var exception = await Assert.ThrowsAsync<JavaScriptException>(() => RunAsync(source));

        Assert.Contains("not add or remove members", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deepClone_of_a_file_is_plain_json_without_its_bytes()
    {
        var (_, result) = await RunAsync("const copy = deepClone(variables.upload); return [copy.content === undefined, copy.name];");

        Assert.Equal("""[true,"doc"]""", result!.Value.GetRawText());
    }

    [Fact]
    public async Task A_file_placed_inside_another_file_fails()
    {
        await Assert.ThrowsAsync<JavaScriptException>(() =>
            RunAsync("variables.files[0].attachment = variables.files[1]; return 1;", variable: "files", value: Files));
    }

    [Fact]
    public async Task A_changed_file_holding_a_non_plain_value_keeps_its_siblings()
    {
        // The toJSON makes the changed file fall back to the engine's serialization, which must not drop the markers of the
        // values written before it.
        var (session, _) = await RunAsync(
            "variables.files[0].name = 'x'; variables.files[1].name = { toJSON() { return 'n'; } }; return 1;", variable: "files", value: Files);

        var written = Assert.Single(session.Writes).Value!.Value;
        Assert.Equal("x", written[0].GetProperty("name").GetString());
        Assert.Equal("aMOpbGxv", written[0].GetProperty("content").GetString());
        Assert.Equal("n", written[1].GetProperty("name").GetString());
        Assert.Equal("Qg==", written[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task A_file_near_the_request_limit_enters_a_script()
    {
        // The input budget counts what the script receives: a file's Base64 content never enters it (spec 1247 D3).
        var bytes = new byte[900_000];
        var large = JsonSerializer.Serialize(Elsa.Primitives.Models.WorkflowFile.FromBytes("doc", "big.bin", null, bytes), Elsa.Serialization.Core.JsonBaseline.Options);

        var (session, result) = await RunAsync(
            "variables.copy = variables.upload; variables.upload.name = 'renamed'; return [variables.upload.fileName, fileToBytes(variables.upload).length];", value: large);

        Assert.Equal("""["big.bin",900000]""", result!.Value.GetRawText());
        // Written out with its content: the result budget, too, counts what the script produced, not the stored bytes.
        Assert.All(session.Writes, write => Assert.Equal(1_200_000, write.Value!.Value.GetProperty("content").GetString()!.Length));
    }

    [Theory]
    // A file's bytes may leave beyond the result limit once per file entered: repeating it counts against the limit.
    [InlineData("return Array(200).fill(variables.upload);")]
    [InlineData("variables.copy = Array(200).fill(variables.upload); return 1;")]
    public async Task Repeating_a_file_does_not_get_around_the_result_limit(string source)
    {
        var large = JsonSerializer.Serialize(Elsa.Primitives.Models.WorkflowFile.FromBytes("doc", "big.bin", null, new byte[900_000]), Elsa.Serialization.Core.JsonBaseline.Options);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(source, value: large));

        Assert.Contains("exceeds the configured limit", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    // Another file with the same visible members: the container is changed, and written with that file's bytes.
    [InlineData("variables.files[0] = variables.other; return 1;", 0)]
    [InlineData("variables.files.reverse(); return 1;", 1)]
    public async Task A_container_holding_another_file_is_changed(string source, int index)
    {
        // "b.txt" has the same name, fileName, contentType and length as the second file, but other bytes.
        const string twins = """[{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1,"content":"Qg=="},{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1,"content":"Qw=="}]""";
        var session = new MultiSession(new() { ["files"] = twins, ["other"] = """{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1,"content":"RA=="}""" });

        await RunAsync(source, session);

        var written = Assert.Single(session.Writes).Value!.Value;
        Assert.Equal(index == 0 ? "RA==" : "Qw==", written[0].GetProperty("content").GetString());
    }

    [Theory]
    // A slot that held plain metadata (a file's visible members, no bytes) now holds a real file: a change.
    [InlineData("""{"meta":{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1}}""", "variables.doc.meta = variables.other; return 1;")]
    [InlineData("""[{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1}]""", "variables.doc[0] = variables.other; return 1;")]
    [InlineData("""{"a":{"meta":{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1}},"x":0}""", "variables.doc.a.meta = variables.other; variables.doc.x = 1; return 1;")]
    public async Task A_file_placed_where_metadata_was_is_written_with_its_bytes(string doc, string source)
    {
        var session = new MultiSession(new() { ["doc"] = doc, ["other"] = """{"name":"b","fileName":"b.txt","contentType":"text/plain","length":1,"content":"RA=="}""" });

        await RunAsync(source, session);

        Assert.Contains("\"content\":\"RA==\"", Assert.Single(session.Writes).Value!.Value.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deep_chain_of_hidden_properties_neither_crashes_nor_writes()
    {
        // The file walk follows only what serialization writes, iteratively: a non-enumerable chain is invisible to it.
        // The regression was a stack overflow, which kills the process: reaching either outcome below is the proof. Under a
        // loaded machine the 200,000-object loop can meet an evaluation limit instead, which is a managed failure.
        var session = new MultiSession(new() { ["upload"] = File, ["doc"] = """{"x":0}""" });

        var exception = await Record.ExceptionAsync(() => RunAsync(
            "variables.upload.name; let o = variables.doc; for (let i = 0; i < 200000; i++) { const n = {}; Object.defineProperty(o, 'h', { value: n }); o = n; } return 1;",
            session));

        if (exception is null)
            Assert.Empty(session.Writes);
    }

    [Fact]
    public async Task A_hidden_file_property_is_no_change()
    {
        var session = new MultiSession(new() { ["upload"] = File, ["doc"] = """{"x":0}""" });

        await RunAsync("Object.defineProperty(variables.doc, 'h', { value: variables.upload, enumerable: false }); return 1;", session);

        Assert.DoesNotContain(session.Writes, write => write.Name == "doc");
    }

    [Fact]
    public async Task A_repeated_key_does_not_make_an_object_a_file()
    {
        // Five members, but "name" twice and no content: plain JSON, so the script sees all of it and fileToBytes refuses it.
        const string repeated = """{"name":"a","name":"b","fileName":"x.txt","contentType":"text/plain","length":1}""";

        var (session, result) = await RunAsync("variables.upload.fileName = 'y'; try { fileToBytes(variables.upload); return 'no'; } catch (e) { return 'refused'; }", value: repeated);

        Assert.Equal("refused", result!.Value.GetString());
        Assert.Equal("y", Assert.Single(session.Writes).Value!.Value.GetProperty("fileName").GetString());
    }

    [Fact]
    public async Task FileToBytes_fails_on_content_that_is_not_base64()
    {
        const string broken = """{"name":"doc","fileName":"a.txt","contentType":"text/plain","length":1,"content":"not base64!"}""";

        var exception = await ThrowsEngineFailureAsync<JavaScriptException>(() => RunAsync("return fileToBytes(variables.upload).length;", value: broken));

        Assert.Contains("fileToBytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sparse_array_with_a_huge_length_fails_without_allocating_it()
    {
        var exception = await ThrowsEngineFailureAsync<JavaScriptException>(() => RunAsync("const a = []; a.length = 4294967295; return bytesToBase64(a);"));

        Assert.Contains("bytesToBase64", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_returned_keeps_its_content()
    {
        var (_, result) = await RunAsync("return variables.upload;");

        Assert.Equal("aMOpbGxv", result!.Value.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Setting_a_files_content_fails()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => RunAsync("variables.upload.content = 'QQ=='; return 1;"));
    }

    [Theory]
    [InlineData("variables.copy = { name: 'a', fileName: 'a.txt', contentType: 'text/plain', length: 1, content: 'QQ==' }; return 1;")]
    [InlineData("return [{ name: 'a', fileName: 'a.txt', contentType: 'text/plain', length: 1, content: 'QQ==' }];")]
    // Through a host function it would come back as a file the script read.
    [InlineData("const f = deepClone({ name: 'a', fileName: 'a.txt', contentType: 'text/plain', length: 1, content: 'QQ==' }); return bytesToString(fileToBytes(f));")]
    public async Task A_script_cannot_create_a_file(string source)
    {
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(source));

        Assert.Contains("cannot create a file", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fileToBytes({ name: 'a', fileName: 'a.txt', contentType: 'text/plain', length: 1, content: 'QQ==' })")]
    [InlineData("fileToBytes(JSON.parse(JSON.stringify(variables.upload)))")]
    public async Task FileToBytes_refuses_a_file_the_script_did_not_read(string expression)
    {
        var exception = await ThrowsEngineFailureAsync<JavaScriptException>(() => RunAsync($"return {expression}.length;"));

        Assert.Contains("fileToBytes", exception.Message, StringComparison.Ordinal);
    }

    private static async Task<(Session Session, JsonElement? Result)> RunAsync(string source, string variable = "upload", string value = File)
    {
        var session = new Session(variable, value);
        return (session, await RunAsync(source, session));
    }

    private static async Task<JsonElement?> RunAsync(string source, IScriptVariableSession session)
    {
        var services = new ServiceCollection();
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var evaluator = scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>();
        var result = await evaluator.EvaluateAsync(new JavaScriptScriptEvaluationRequest(source, JsonSerializer.SerializeToElement(new { }), CancellationToken.None)
        {
            Variables = session
        });
        return result.Value;
    }

    private sealed class MultiSession(Dictionary<string, string> values) : IScriptVariableSession
    {
        public List<(string Name, JsonElement? Value)> Writes { get; } = [];
        public IReadOnlyList<string> CandidateNames { get; } = [.. values.Keys];
        public bool HasReadProtectedValue => false;
        public bool IsReadOnly(string name) => false;

        public ExpressionVariableRead Read(string name) =>
            values.TryGetValue(name, out var json) ? ExpressionVariableRead.Present(JsonSerializer.Deserialize<JsonElement>(json)) : ExpressionVariableRead.Missing;

        public void Write(string name, JsonElement? written) => Writes.Add((name, written?.Clone()));
    }

    private sealed class Session(string variable, string value) : IScriptVariableSession
    {
        public List<(string Name, JsonElement? Value)> Writes { get; } = [];
        public IReadOnlyList<string> CandidateNames { get; } = [variable, "copy"];
        public bool HasReadProtectedValue => false;
        public bool IsReadOnly(string name) => false;

        public ExpressionVariableRead Read(string name) =>
            name == variable ? ExpressionVariableRead.Present(JsonSerializer.Deserialize<JsonElement>(value)) : ExpressionVariableRead.Present(JsonSerializer.Deserialize<JsonElement>("null"));

        public void Write(string name, JsonElement? written) => Writes.Add((name, written?.Clone()));
    }

    // An engine failure reaches the caller wrapped; the tests assert on the engine exception inside.
    private static async Task<T> ThrowsEngineFailureAsync<T>(Func<Task> work)
        where T : Exception
    {
        var failure = await Assert.ThrowsAsync<JavaScriptEvaluationException>(work);
        return Assert.IsType<T>(failure.InnerException);
    }
}
