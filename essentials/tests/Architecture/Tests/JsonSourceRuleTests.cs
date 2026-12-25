using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Elsa.Architecture.Tests;

/// <summary>
/// JSON options start from <c>JsonBaseline</c> and a hash of JSON comes from <c>JsonHashInput</c> (ADR 0091,
/// docs/serialization.md). The rule reads source text, so it runs in seconds.
/// </summary>
public sealed class JsonSourceRuleTests
{
    // The files that may do otherwise, each with its reason. A file that no longer needs its entry fails the test.
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        ["essentials/src/Serialization/Core/JsonBaseline.cs"] = "Defines the baseline.",
        ["essentials/src/Serialization/Core/JsonHashInput.cs"] = "Defines the hash profile, which stays fixed when the baseline changes.",
        ["essentials/src/Activities/Contracts/Activity.cs"] = "The activity contract package references no Elsa package.",
        ["essentials/src/Activities/Testing/ActivityConformance.cs"] = "The activity test kit references only the contract package.",
        ["essentials/src/Cli/Worker/WorkerJson.cs"] = "The CLI worker protocol is shared with a process that loads no Elsa package.",
        ["essentials/src/Activities/Primitives/Elsa.Activities.Primitives/Activities/LogTemplate.cs"] = "Writes log text, not JSON data: characters stay as they are.",
        ["essentials/src/ActorFoundation/BuiltIn/Durable/DurableKeyJson.cs"] = "The actor foundation owns its storage format and references no serialization package.",
        ["essentials/src/ActorFoundation/BuiltIn/Durable/FoundationRootCreator.cs"] = "The actor foundation references no serialization package; the keyed hash names a new actor.",
        ["essentials/src/ActorFoundation/BuiltIn/Durable/JobResultEncoding.cs"] = "The actor foundation owns its storage format and references no serialization package.",
        ["essentials/src/ActorFoundation/BuiltIn/PostgreSql/PostgresReplyFrames.cs"] = "The actor foundation owns its storage format and references no serialization package.",
        ["essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore/RootAdmissionWire.cs"] = "The actor foundation owns its storage format and references no serialization package.",
        ["essentials/src/Workflows/Runtime/Graph/Internal/FlowchartStatePersister.cs"] = "The graph engine references no serialization package.",
        ["essentials/src/Workflows/Runtime/Native/Model/Conversions.cs"] = "The engine model references no serialization package; this writes a value as text.",
        ["essentials/src/Workflows/Runtime/WorkflowActor/MigrationPlanControl.cs"] = "The workflow actor references no serialization package; it signs plan commands and derives operation ids.",
        ["essentials/src/Workflows/Runtime/WorkflowActor/MigrationPlanDispatch.cs"] = "The workflow actor references no serialization package; the hash is an operation id.",
        ["extensions/Elsa3/src/Activities/Design/Import/Elsa3.Activities.Design.Import/Services/Elsa3ExportFileReader.cs"] = "Reads Elsa 3's own export format.",
    };

    [Fact]
    public void Shipped_code_takes_JSON_options_and_hashes_from_the_baseline()
    {
        var findings = new[] { "essentials/src", "extensions", "server", "studio/src" }.SelectMany(Sources).AsParallel()
            .SelectMany(path => JsonSourceRules.Scan(CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Join(RepoPaths.RepoRoot, path))).GetRoot())
                .Select(finding => (Path: path, finding.Line, finding.Source)))
            .OrderBy(finding => finding.Path, StringComparer.Ordinal).ThenBy(finding => finding.Line).ToArray();

        var refused = findings.Where(finding => !Exceptions.ContainsKey(finding.Path)).Select(finding => $"{finding.Path}:{finding.Line}: {finding.Source}").ToArray();
        Assert.True(refused.Length == 0,
            $"Build JSON options from JsonBaseline.Options, and hash JSON with JsonHashInput.Hash (docs/serialization.md):\n{string.Join('\n', refused)}");
        Assert.Empty(Exceptions.Keys.Except(findings.Select(finding => finding.Path)));
    }

    [Theory]
    [InlineData("object x = new JsonSerializerOptions();")]
    [InlineData("object x = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };")]
    [InlineData("JsonSerializerOptions? x = new();")]
    [InlineData("JsonSerializerOptions X { get; } = new() { MaxDepth = 8 };")]
    [InlineData("JsonSerializerOptions X() => new();")]
    [InlineData("JsonSerializerOptions X() { return new(); }")]
    [InlineData("JsonSerializerOptions X { get => new(); }")]
    [InlineData("JsonSerializerOptions X { get { return new(); } }")]
    [InlineData("void X() { JsonSerializerOptions Local() => new(); }")]
    [InlineData("void X() { JsonSerializerOptions Local() { return new(); } }")]
    [InlineData("JsonSerializerOptions x = new(JsonSerializerDefaults.Web);")]
    [InlineData("object x = JsonSerializerOptions.Web;")]
    [InlineData("object X(object v) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(v));")]
    [InlineData("object X(JsonElement v) => SHA256.HashData(Encoding.UTF8.GetBytes(v.GetRawText()));")]
    [InlineData("object X(object v) { var bytes = JsonSerializer.SerializeToUtf8Bytes(v); return SHA256.HashData(bytes); }")]
    [InlineData("object X(object v) { var json = JsonSerializer.Serialize(v); var bytes = Encoding.UTF8.GetBytes(json); return SHA256.HashData(bytes); }")]
    [InlineData("object X(byte[] key, object v) => HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(v));")]
    [InlineData("object X(object v) => SHA256.Create().ComputeHash(JsonSerializer.SerializeToUtf8Bytes(v));")]
    [InlineData("void X(IncrementalHash hash, object v) => hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(v));")]
    [InlineData("bool X(object v, byte[] to) => SHA256.TryHashData(JsonSerializer.SerializeToUtf8Bytes(v), to, out _);")]
    public void Refuses(string member) => Assert.Single(Scan(member));

    [Theory]
    [InlineData("JsonSerializerOptions x = new(JsonBaseline.Options) { MaxDepth = 8 };")]
    [InlineData("object x = new JsonSerializerOptions(JsonBaseline.Options);")]
    [InlineData("JsonSerializerOptions X() { Use(() => { return new(); }); return Json; }")]
    [InlineData("object X(object v) => JsonHashInput.Hash(v);")]
    [InlineData("object X(string v) => SHA256.HashData(Encoding.UTF8.GetBytes(v));")]
    [InlineData("object X(string v, object o) { Use(JsonSerializer.Serialize(o, Json)); return SHA256.HashData(Encoding.UTF8.GetBytes(v)); }")]
    [InlineData("[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)] class Context;")]
    [InlineData("void X(object v, string s) { { var b = JsonSerializer.SerializeToUtf8Bytes(v); Use(b); } { var b = Encoding.UTF8.GetBytes(s); SHA256.HashData(b); } }")]
    public void Accepts(string member) => Assert.Empty(Scan(member));

    private static JsonSourceRules.Finding[] Scan(string member) =>
        [.. JsonSourceRules.Scan(CSharpSyntaxTree.ParseText($"class C {{ {member} }}").GetRoot())];

    private static IEnumerable<string> Sources(string root) =>
        Directory.EnumerateFiles(Path.Join(RepoPaths.RepoRoot, root), "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(RepoPaths.RepoRoot, file).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part is "obj" or "bin" or "tests" or "node_modules"));
}
