using System.Text.Json;
using Elsa.Studio.Hosting;
using Innovation.Studio;

// Keep Studio's current dependency graph separate from the versioned ElsaScript execution host.
if (args.Length is < 1 or > 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var backend) ||
    backend.Scheme != "http" || backend.Host != "127.0.0.1" || backend.Port <= 0 ||
    backend.UserInfo.Length != 0 || backend.PathAndQuery != "/elsascript" || backend.Fragment.Length != 0)
    throw new ArgumentException("Supply the local URL printed by elsascript studio.");

ushort port = 0;
if (args.Length == 2 && !ushort.TryParse(args[1], out port))
    throw new ArgumentException("Expected a local Studio port.");

using var client = new HttpClient(new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    UseProxy = false
});
client.DefaultRequestHeaders.Add("X-ElsaScript", "1");

await using var app = StudioShell.Create("shells.json", port: port);
app.UseElsaStudio();
app.MapMethods("/innovation/{**route}", ["GET", "POST"], async (HttpContext context) =>
{
    var request = context.Request;
    var target = new UriBuilder(backend) { Path = request.Path, Query = request.QueryString.Value }.Uri;
    using var message = new HttpRequestMessage(new HttpMethod(request.Method), target);
    if (HttpMethods.IsPost(request.Method))
    {
        message.Content = new StreamContent(request.Body);
        message.Content.Headers.ContentType = new("application/json");
    }
    try
    {
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
    catch (HttpRequestException) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status502BadGateway;
        await context.Response.WriteAsJsonAsync(new { error = "The local ElsaScript backend is unavailable." });
    }
});
await StudioShell.ServeAsync(app, openBrowser: false, listening: url => Console.WriteLine(JsonSerializer.Serialize(new { url })));
