using Jint.Runtime;
using Xunit;

namespace Elsa.Expressions.JavaScript.Jint.Tests;

/// <summary>Spec 1247 FR-008: a byte array written to a variable fails; converted first, it is written as text.</summary>
public sealed partial class ScriptBodyVariableEvaluationTests
{
    [Fact]
    public async Task Writing_binary_data_to_a_variable_fails_and_writes_nothing()
    {
        var session = new FakeSession(Order);

        var exception = await Assert.ThrowsAsync<JavaScriptException>(() =>
            EvaluateAsync("variables.order = bytesFromString('x'); return 1;", session, new RecordingWarningSink()));

        Assert.Contains("bytesToBase64", exception.Message, StringComparison.Ordinal);
        Assert.Empty(session.Writes);
    }

    [Fact]
    public async Task Bytes_converted_to_base64_are_written_as_text()
    {
        var (session, _) = await RunAsync("variables.order = bytesToBase64(bytesFromString('Tove')); return 1;");

        Assert.Equal("\"VG92ZQ==\"", Assert.Single(session.Writes).Value!.Value.GetRawText());
    }
}
