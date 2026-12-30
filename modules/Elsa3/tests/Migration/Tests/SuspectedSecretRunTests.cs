using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Migration.Cli;
using Elsa3.Migration.Tests.Support;

namespace Elsa3.Migration.Tests;

/// <summary>Suspected secrets through the whole pipeline: the reports name every field and never the value, whatever refuses it.</summary>
[Collection(nameof(CompositionCollection))]
public sealed class SuspectedSecretRunTests
{
    private const string Secret = "madeUpSentinel1237";

    [Fact]
    public async Task The_reports_and_the_console_name_the_fields_and_never_a_value()
    {
        using var host = new TestHostFolder();
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        // One that converts, and one for each way in which the converter or Elsa 4 looks into a value and refuses it.
        Write(export, "converts", "Elsa.WriteLine", "text", "Literal", $"password={Secret}");
        Write(export, "header", "Elsa.SendHttpRequest", "requestHeaders", "Object", $$"""{"Authorization":"{{Secret}}"}""");
        Write(export, "broken-headers", "Elsa.SendHttpRequest", "requestHeaders", "Object", $$"""{"Authorization":"{{Secret}}" {{Secret}}""");
        Write(export, "broken-script", "Elsa.WriteLine", "text", "JavaScript", $"const password = '{Secret}' {Secret} (;");
        Write(export, "unknown-function", "Elsa.WriteLine", "text", "JavaScript", $"password = '{Secret}'; return acmeSignIn(password);");
        Write(export, "broken-liquid", "Elsa.WriteLine", "text", "Liquid", $"{{% assign password = '{Secret}' %}}{{% {Secret} %}}");
        Write(export, "csharp", "Elsa.WriteLine", "text", "CSharp", $"var password = \"{Secret}\"; return {Secret};");
        Write(export, "wrong-type", "Elsa.WriteHttpResponse", "statusCode", "Literal", $"password={Secret}");
        Write(export, "wrong-date", "Elsa.StartAt", "dateTime", "Literal", $"password={Secret}");
        Write(export, "wrong-cron", "Elsa.Cron", "cronExpression", "Literal", $"password={Secret}");
        Write(export, "wrong-path", "Elsa.HttpEndpoint", "path", "Literal", $"{{x?password={Secret}");
        Write(export, "wrong-flag", "Elsa.BulkDispatchWorkflows", "waitForCompletion", "Literal", $"password={Secret}");
        Write(export, "unquoted", "Elsa.SendHttpRequest", "authorization", "JavaScript", Secret);
        Write(export, "unknown-member", "Elsa.WriteLine", "password", "Literal", Secret);
        var output = Path.Combine(host.Root, "out");
        using var console = new StringWriter();
        using var error = new StringWriter();

        await MigrationCommandLine.RunAsync(["workflows", "inventory", export, "--out", output, "--source-http-timeout", "00:01:40"], console, error, host.Wiring, CancellationToken.None);

        Assert.Equal(string.Empty, error.ToString());
        var json = File.ReadAllText(Path.Combine(output, "report.json"));
        ReportRenderingTests.AssertValid(File.ReadAllBytes(Path.Combine(output, "report.json")));
        using var report = JsonDocument.Parse(json);
        var fields = report.RootElement.GetProperty("suspectedSecrets").GetProperty("findings").EnumerateArray()
            .Select(secret => $"{secret.GetProperty("definitionId").GetString()}.{secret.GetProperty("field").GetString()}");
        Assert.Equal(
            [
                "broken-headers.requestHeaders", "broken-liquid.text", "broken-script.text", "converts.text", "csharp.text", "header.requestHeaders",
                "unknown-function.text", "unknown-member.password", "unquoted.authorization", "wrong-cron.cronExpression", "wrong-date.dateTime", "wrong-flag.waitForCompletion",
                "wrong-path.path", "wrong-type.statusCode"
            ],
            fields);
        Assert.DoesNotContain(Secret, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, File.ReadAllText(Path.Combine(output, "report.html")), StringComparison.OrdinalIgnoreCase);
        var lines = console.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.StartsWith("Suspected secrets: 14,", lines[^2], StringComparison.Ordinal);
        Assert.Equal(output, lines[^1]);
    }

    private static void Write(string export, string id, string activityType, string input, string language, string value) =>
        File.WriteAllText(Path.Combine(export, id + ".json"), new JsonObject
        {
            ["id"] = id + "-v1",
            ["definitionId"] = id,
            ["name"] = id,
            ["version"] = 1,
            ["isLatest"] = true,
            ["isPublished"] = true,
            ["root"] = new JsonObject
            {
                ["id"] = "Step",
                ["nodeId"] = "Workflow1:Step",
                ["type"] = activityType,
                ["version"] = 1,
                [input] = new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = language, ["value"] = value } }
            }
        }.ToJsonString());
}
