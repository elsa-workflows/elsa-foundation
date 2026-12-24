using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Workbench.Tests;

public static class WorkbenchConfigurationFile
{
    private const string LocalHost = "127.0.0.1";

    public static void PrepareReloadObservation(string directory) =>
        WriteValue(Path.Combine(directory, "appsettings.json"), ["AllowedHosts"], LocalHost);

    public static Task WriteOpenIddictSigningKeyAsync(WorkbenchProcess host, string path, string value) =>
        WriteAndObserveAsync(host, path, root => SetValue(root,
            ["CShells", "Shells", "default", "Features", "FoundationIdentityOpenIddict", "SigningKey"], value));

    /// <summary>Writes <paramref name="value"/> at <paramref name="segments"/>; a <see langword="null"/> value writes JSON <c>null</c>.</summary>
    public static void WriteValue(string path, IReadOnlyList<string> segments, object? value)
    {
        var root = Read(path);
        SetValue(root, segments, value);
        WriteAtomically(path, root);
    }

    public static void SetValue(JsonObject root, IReadOnlyList<string> segments, object? value) =>
        Update(root, segments, (parent, key) => parent[key] = JsonValue.Create(value));

    public static void RemoveValue(string path, IReadOnlyList<string> segments)
    {
        var root = Read(path);
        Update(root, segments, (parent, key) => parent.Remove(key));
        WriteAtomically(path, root);
    }

    public static async Task WriteAndObserveAsync(WorkbenchProcess host, string path, Action<JsonObject> edit)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await WriteAndObserveAsync(host, path, edit, deadline.Token);
    }

    public static async Task WriteAndAssertBlueprintValueAsync(WorkbenchProcess host, string path,
        Action<JsonObject> edit, string key, string value)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await WriteAndObserveAsync(host, path, edit, deadline.Token);
        await AssertBlueprintValueAsync(host, key, value, deadline.Token);
    }

    private static async Task WriteAndObserveAsync(WorkbenchProcess host, string path, Action<JsonObject> edit,
        CancellationToken cancellationToken)
    {
        var probeHost = $"reload-{Guid.NewGuid():N}.example.invalid";
        Assert.Equal(HttpStatusCode.BadRequest, await ReadProbeAsync(host, probeHost, cancellationToken));

        // The live host filter observes the same file replacement without composing a shell blueprint.
        var root = Read(path);
        edit(root);
        root["AllowedHosts"] = $"{LocalHost};{probeHost}";
        WriteAtomically(path, root);

        while (true)
        {
            var status = await ReadProbeAsync(host, probeHost, cancellationToken);
            if (status == HttpStatusCode.OK)
                return;
            Assert.Equal(HttpStatusCode.BadRequest, status);
            await Task.Delay(100, cancellationToken);
        }
    }

    public static async Task AssertBlueprintValueAsync(WorkbenchProcess host, string key, string value)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await AssertBlueprintValueAsync(host, key, value, deadline.Token);
    }

    private static async Task AssertBlueprintValueAsync(WorkbenchProcess host, string key, string value,
        CancellationToken cancellationToken)
    {
        using var response = await host.ManagementClient.GetAsync("/_admin/shells/default/blueprint", cancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"Authored blueprint GET returned HTTP {(int)response.StatusCode}.");
        var snapshot = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: cancellationToken);
        Assert.Equal(value, snapshot?["configurationData"]?[key]?.ToString());
    }

    private static async Task<HttpStatusCode> ReadProbeAsync(WorkbenchProcess host, string probeHost, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = probeHost;
        using var response = await host.Client.SendAsync(request, cancellationToken);
        return response.StatusCode;
    }

    private static JsonObject Read(string path) =>
        (File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() : null) ?? new JsonObject();

    private static void Update(JsonObject root, IReadOnlyList<string> segments, Action<JsonObject, string> update)
    {
        var current = root;
        foreach (var segment in segments.Take(segments.Count - 1))
        {
            current[segment] ??= new JsonObject();
            current = current[segment]!.AsObject();
        }

        update(current, segments[^1]);
    }

    public static void WriteAtomically(string path, JsonObject root)
    {
        var temporary = path + ".candidate";
        File.WriteAllText(temporary, root.ToJsonString());
        File.Move(temporary, path, overwrite: true);
    }
}
