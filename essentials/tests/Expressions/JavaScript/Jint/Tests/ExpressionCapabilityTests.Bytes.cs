using Elsa.Expressions.JavaScript.Core.Exceptions;
using System.Text;
using System.Text.Json;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Jint.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Expressions.JavaScript.Jint.Tests;

/// <summary>
/// Spec 1247 D3: the byte built-ins work on real <c>Uint8Array</c>s in bindings and scripts alike, and a byte array
/// cannot leave a script.
/// </summary>
public sealed partial class ExpressionCapabilityTests
{
    [Fact]
    public async Task Byte_helpers_match_elsa_3_and_round_trip()
    {
        var (binding, script) = await BothAsync(
            "[bytesToBase64(bytesFromString('Tove')), bytesToString(bytesFromBase64('VG92ZQ==')), bytesToString([72, 105]), bytesFromString('é').length]");

        foreach (var result in new[] { binding, script })
            Assert.Equal("[\"VG92ZQ==\",\"Tove\",\"Hi\",2]", result.GetRawText());
    }

    [Theory]
    [InlineData("fileToBytes(null)", "fileToBytes")]
    [InlineData("fileToBytes({ name: 'x' })", "fileToBytes")]
    [InlineData("bytesToString('text')", "bytesToString")]
    [InlineData("bytesToString([256])", "bytesToString")]
    [InlineData("bytesFromBase64('not base64!')", "bytesFromBase64")]
    public async Task A_wrong_argument_fails_naming_the_function(string expression, string function)
    {
        await using var provider = Build();
        await using var scope = provider.CreateAsyncScope();

        var exceptionFailure = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateBindingAsync(scope, expression));
        var exception = Assert.IsType<JavaScriptException>(exceptionFailure.InnerException);
        Assert.Contains(function, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bytesFromString('x')")]
    [InlineData("({ data: bytesFromString('x') })")]
    [InlineData("[new ArrayBuffer(2)]")]
    public async Task Binary_data_returned_from_a_binding_or_script_fails(string expression)
    {
        await using var provider = Build();
        await using var scope = provider.CreateAsyncScope();

        var bindingFailure = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateBindingAsync(scope, expression));
        var binding = Assert.IsType<JavaScriptException>(bindingFailure.InnerException);
        Assert.Contains("bytesToBase64", binding.Message, StringComparison.Ordinal);
        var scriptFailure = await Assert.ThrowsAsync<JavaScriptEvaluationException>(async () => await scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>()
            .EvaluateAsync(new JavaScriptScriptEvaluationRequest($"return {expression};", JsonSerializer.SerializeToElement(new { }), CancellationToken.None)));
        var script = Assert.IsType<JavaScriptException>(scriptFailure.InnerException);
        Assert.Contains("bytesToString", script.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Binary_data_passed_to_a_host_function_fails()
    {
        var echo = new JavaScriptHostFunctionDeclaration("acme.echo", call => call.Arguments[0]);
        await using var provider = Build(services => services.AddSingleton(echo));
        await using var scope = provider.CreateAsyncScope();

        var exceptionFailure = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateBindingAsync(scope, "acme.echo(bytesFromString('x'))"));
        var exception = Assert.IsType<JavaScriptException>(exceptionFailure.InnerException);
        Assert.Contains("bytesToBase64", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_host_function_cannot_take_a_byte_built_in_name()
    {
        using var provider = Build(services => services.AddSingleton(new JavaScriptHostFunctionDeclaration(JavaScriptBuiltInFunctions.FileToBytes, _ => default)));

        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetServices<CShells.Lifecycle.IShellInitializer>().ToArray());

        Assert.Contains("'fileToBytes'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scripts_own_JSON_stringify_of_bytes_is_unaffected()
    {
        var (binding, _) = await BothAsync("JSON.stringify(bytesFromString('A'))");

        Assert.Equal("{\"0\":65}", binding.GetString());
    }
}
