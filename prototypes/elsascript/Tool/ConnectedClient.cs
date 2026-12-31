using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ElsaScript.Cli;

// A connected command never constructs Project, restores packages or opens a local execution store.
internal sealed partial class ConnectedClient(HttpClient client, Command command, Output output, string target)
{
    private sealed record Connection(string Url, string TokenEnvironment);

    public static async Task<int> ExecuteAsync(Command command, Output output, CancellationToken token)
    {
        var connect = command.Name == "connect";
        var name = (connect ? command.Get("--name") : command.Get("--target")) ?? "";
        if (!Regex.IsMatch(name, @"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,62}\z"))
            throw new ArgumentException("Supply a connection name with --name or --target. Use letters, digits, _ or -.");
        var directory = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".elsascript", "connections");
        var path = Path.Join(directory, name + ".json");
        if (connect && File.Exists(path) && !command.Has("--replace"))
            throw new ArgumentException("Connection already exists. Use --replace to change it.");
        if (!connect && !File.Exists(path)) throw new ArgumentException($"Unknown connection '{name}'. Use connect first.");
        var profile = connect ? new Connection(command.Target!, command.Get("--token-env") ?? "ELSASCRIPT_TOKEN") :
            JsonSerializer.Deserialize<Connection>(await File.ReadAllTextAsync(path, token))
                ?? throw new InvalidDataException("Invalid connection.");
        if (!Uri.TryCreate(profile.Url, UriKind.Absolute, out var url) || url.UserInfo != "" || url.Query != "" ||
            url.Fragment != "" || !(url.Scheme == "https" || url.Scheme == "http" &&
                IPAddress.TryParse(url.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip)))
            throw new ArgumentException("Use an HTTPS base URL without credentials, query or fragment. HTTP is limited to loopback IPs.");
        if (!Regex.IsMatch(profile.TokenEnvironment, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            throw new ArgumentException("Expected a token environment variable name.");
        var secret = Environment.GetEnvironmentVariable(profile.TokenEnvironment);
        if (string.IsNullOrWhiteSpace(secret) || secret.Any(char.IsWhiteSpace))
            throw new ArgumentException($"Set {profile.TokenEnvironment} to the bearer token for {name}.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(url.AbsoluteUri.TrimEnd('/') + "/elsascript/v1/"),
            Timeout = TimeSpan.FromSeconds(45)
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var remote = new ConnectedClient(http, command, output, name);
        if (!connect) return await remote.RunAsync(token);

        var catalog = await remote.SendAsync("catalog", null, token);
        if (catalog.GetProperty("protocol").GetInt32() != 1) throw new InvalidDataException("Incompatible ElsaScript host.");
        Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(profile), token);
            File.Move(temporary, path, command.Has("--replace"));
        }
        finally { File.Delete(temporary); }
        var subject = catalog.GetProperty("subject").GetString();
        output.Print(new { name, url, subject }, $"Connected to {name} as {subject} · {url}");
        return 0;
    }

    private async Task<int> RunAsync(CancellationToken token)
    {
        if (command.Name is "preview" or "pull" or "proposal" or "publish" or "audit" ||
            command.Name == "run" && command.Has("--draft"))
            return await AuthorAsync(token);
        if (command.Name == "catalog")
        {
            var catalog = await SendAsync("catalog", null, token);
            var lines = new List<string> { $"{target} · {catalog.GetProperty("subject")}", "Exports" };
            if (catalog.TryGetProperty("drafts", out var enabled))
                lines.Insert(1, $"Draft host: {(enabled.GetBoolean() ? "enabled" : "disabled")}");
            foreach (var export in catalog.GetProperty("exports").EnumerateArray())
                lines.Add($"  {export.GetProperty("module")}.{export.GetProperty("name")}{Signature(export)}  [{export.GetProperty("kind")}]");
            lines.Add("Published workflows");
            foreach (var workflow in catalog.GetProperty("workflows").EnumerateArray())
                lines.Add($"  {workflow.GetProperty("id")}{Signature(workflow)}  v{workflow.GetProperty("version")}" +
                    (workflow.TryGetProperty("ownership", out var owner) ? $"  [{owner}]" : "") +
                    (workflow.GetProperty("canStart").GetBoolean() ? "" : "  (reference only)"));
            output.Print(catalog, string.Join('\n', lines));
            return 0;
        }
        if (command.Name == "check")
        {
            if (!command.Target!.EndsWith(".elsa", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select an .elsa source file.");
            var source = await File.ReadAllTextAsync(command.Target, token);
            var result = await SendAsync("check", new { source, entry = command.Get("--entry") }, token);
            output.Print(result, $"Valid · {result.GetProperty("entry")} on {target}");
            return 0;
        }
        if (command.Name == "run")
        {
            var key = command.Get("--key") ?? Guid.NewGuid().ToString("N");
            if (key.Length is < 1 or > 128 || key.Any(c => c is < '!' or > '~'))
                throw new ArgumentException("Use a start key of 1–128 visible ASCII characters.");
            var inputs = command.Inputs();
            Console.Error.WriteLine($"Start key {key} · reuse with the same target, identity and inputs if interrupted.");
            try
            {
                var receipt = await SendAsync("starts", new { definition = command.Target, inputs, key }, token);
                output.Print(receipt, $"{(receipt.GetProperty("replayed").GetBoolean() ? "Existing" : "Started")} run {receipt.GetProperty("run")}\n" +
                    $"elsascript wait {receipt.GetProperty("run")} --target {target}");
                return 0;
            }
            catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or JsonException)
            {
                throw new IOException($"Start unconfirmed. Retry with --key {key} on {target} with the same identity and inputs.", e);
            }
        }

        var id = command.Target!;
        if (id.Length is < 8 or > 64 || !id.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Use a full run ID or at least eight hexadecimal characters.");
        var prefix = command.Has("--draft") ? "drafts/runs/" : "runs/";
        var path = prefix + id;
        if (command.Name == "cancel")
        {
            var receipt = await SendAsync(path + "/cancel", new { }, token);
            output.Print(receipt, $"Cancelled {receipt.GetProperty("run")}");
            return 0;
        }
        if (command.Name is "approve" or "reject")
        {
            var task = command.Get("--task");
            if (task == null)
            {
                var view = await SendAsync(path, null, token);
                var tasks = view.GetProperty("tasks");
                if (tasks.GetArrayLength() != 1) throw new ArgumentException(tasks.GetArrayLength() == 0
                    ? "No open approval for this run." : "Select one open task with --task ID.");
                task = tasks[0].GetProperty("id").GetString();
                path = prefix + view.GetProperty("run").GetString();
            }
            var receipt = await SendAsync(path + "/decision", new { task, approve = command.Name == "approve" }, token);
            output.Print(receipt, $"{(command.Name == "approve" ? "Approved" : "Rejected")} task {task} · run {receipt.GetProperty("run")}");
            return 0;
        }
        var pending = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            JsonElement view;
            try { view = await SendAsync(path, null, token); }
            catch (NotVisible) when (command.Name == "wait" && pending.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(350, token);
                continue;
            }
            if (command.Name != "wait" || view.GetProperty("status").GetString() != "Running" ||
                view.GetProperty("tasks").GetArrayLength() != 0)
                return output.Report(command.Name, view, target + (command.Has("--draft") ? " --draft" : ""));
            path = prefix + view.GetProperty("run").GetString();
            await Task.Delay(500, token);
        }
    }

    private static string Signature(JsonElement item)
    {
        var signature = item.GetProperty("signature");
        var inputs = item.GetProperty("parameters").EnumerateArray().Zip(signature.GetProperty("inputs").EnumerateArray(),
            (name, type) => $"{name}: {type.GetProperty("name")}");
        return $"({string.Join(", ", inputs)}): {signature.GetProperty("result").GetProperty("name")}";
    }

    private sealed class NotVisible() : Exception("Run not visible yet or unknown.");

    private async Task<JsonElement> SendAsync(string path, object? body, CancellationToken token)
    {
        using var response = body == null ? await client.GetAsync(path, token) :
            await client.PostAsJsonAsync(path, body, token);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Authentication failed. Check the target token.");
        if (response.StatusCode == HttpStatusCode.Forbidden) throw new UnauthorizedAccessException($"Not authorized for {command.Name} on {target}.");
        if (response.StatusCode == HttpStatusCode.NotFound && body == null && (path.StartsWith("runs/", StringComparison.Ordinal) || path.StartsWith("drafts/runs/", StringComparison.Ordinal)))
            throw new NotVisible();
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            var error = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            if (error.TryGetProperty("error", out var message))
            {
                if (error.TryGetProperty("line", out var line)) throw new RemoteDiagnostic(message.GetString()!, line.GetInt32());
                throw new ArgumentException(message.GetString());
            }
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(token);
    }
}

internal sealed class RemoteDiagnostic(string message, int line) : Exception(message)
{
    public int Line => line;
}
