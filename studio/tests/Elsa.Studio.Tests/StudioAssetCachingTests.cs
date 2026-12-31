using System.Net;
using Elsa.Studio.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.Studio.Tests;

/// <summary>
/// Stable-URL entry points import content-hashed chunks that a rebuild deletes, so every served asset must be revalidated
/// before reuse through the public Hosting pipeline.
/// </summary>
public sealed class StudioAssetCachingTests : IAsyncLifetime
{
    private const string HostAssemblyId = "Acme.Studio.Host";
    private const string ModuleEntry = "studio/modules/acme/module.js";
    private const string ModuleSource = "export const register = () => {};";
    private const string HostModuleUrl = "/" + ModuleEntry;
    private const string HostContentModuleUrl = "/_content/" + HostAssemblyId + "/" + ModuleEntry;
    private const string SpaRouteUrl = "/workflows/definitions";
    private const string PublishedUrl = "/studio/assets/published.js";
    private readonly string _root = Path.Join(Path.GetTempPath(), $"elsa-asset-caching-{Guid.NewGuid():N}");
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    // Publishing writes it beside the app's assembly, which is the only place ASP.NET Core looks for it.
    private static string PublishedManifest => Path.Join(AppContext.BaseDirectory, HostAssemblyId + ".staticwebassets.endpoints.json");
    private string WebRoot => Path.Join(_root, "wwwroot");

    [Theory]
    [InlineData(HostModuleUrl)]
    [InlineData(HostContentModuleUrl)] // A module's static web assets, as the manifest addresses them.
    [InlineData("/studio/index.html")]
    [InlineData(SpaRouteUrl)] // SPA fallback to studio/index.html.
    public async Task ServedAssetsMustBeRevalidated(string path)
    {
        using var response = await _client.GetAsync(path);

        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoCache, $"Expected Cache-Control: no-cache on {path}.");
        Assert.NotNull(response.Content.Headers.LastModified);
    }

    [Fact]
    public async Task PublishedFilesAreSentFromTheirCompressedCopyAndRevalidated()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PublishedUrl);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        using var response = await _client.SendAsync(request);

        response.EnsureSuccessStatusCode();
        Assert.Equal(["gzip"], response.Content.Headers.ContentEncoding);
        Assert.Equal("compressed copy", await response.Content.ReadAsStringAsync());
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task APublishedFileThatIsGoneIsNotFound()
    {
        File.Delete(Path.Join(WebRoot, "studio", "assets", "published.js.gz"));
        using var request = new HttpRequestMessage(HttpMethod.Get, PublishedUrl);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(HostModuleUrl)]
    [InlineData(HostContentModuleUrl)]
    [InlineData(SpaRouteUrl)]
    public async Task RevalidatingAnUnchangedAssetIsANotModified(string path)
    {
        using var first = await _client.GetAsync(path);
        using var revalidation = new HttpRequestMessage(HttpMethod.Get, path);
        revalidation.Headers.IfModifiedSince = first.Content.Headers.LastModified;

        using var second = await _client.SendAsync(revalidation);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Theory]
    [InlineData("/workflows/triggers/deliveries/dv1.example")]
    [InlineData("/acme/resources/identifier.with.dots")]
    public async Task HtmlNavigationToAnOpaqueDottedIdentityLoadsTheRevalidatingSpa(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("text/html");
        using var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Equal("<!doctype html>", await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoCache);
        Assert.NotNull(response.Content.Headers.LastModified);
    }

    [Fact]
    public Task HtmlNavigationAcceptsOpaqueIdentitiesLongerThanAFileName() =>
        HtmlNavigationToAnOpaqueDottedIdentityLoadsTheRevalidatingSpa("/workflows/triggers/deliveries/dv1." + new string('a', 1024));

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/javascript")]
    [InlineData("*/*")]
    [InlineData("text/html;q=0,application/json")]
    [InlineData("not a media type")]
    public async Task MissingFileLikeResourcesDoNotBecomeSpaDocumentsForOtherRequests(string accept)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/acme/resources/identifier.with.dots");
        request.Headers.TryAddWithoutValidation("Accept", accept);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/_elsa/unknown-api/dv1.example", "text/html")]
    [InlineData("/_elsa/unknown-api", "text/html")]
    [InlineData("/_content/Acme.Studio.Host/studio/modules/acme/missing.js", "*/*")]
    public async Task UnknownApiAndMissingModuleAssetsRetainTheirNotFoundResponse(string path, string accept)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd(accept);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(HostModuleUrl)]
    [InlineData(HostContentModuleUrl)]
    public async Task BrowserNavigationToAnExistingModuleStillServesItsScript(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("text/html");
        using var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Equal(ModuleSource, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task DottedIdentityNavigationRetainsConditionalAndHeadResponses()
    {
        const string path = "/workflows/triggers/deliveries/dv1.example";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("text/html");
        using var first = await _client.SendAsync(request);
        first.EnsureSuccessStatusCode();
        using var conditional = new HttpRequestMessage(HttpMethod.Get, path);
        conditional.Headers.Accept.ParseAdd("text/html");
        conditional.Headers.IfModifiedSince = first.Content.Headers.LastModified;
        using var revalidated = await _client.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, revalidated.StatusCode);
        using var head = new HttpRequestMessage(HttpMethod.Head, path);
        head.Headers.Accept.ParseAdd("text/html");
        using var metadata = await _client.SendAsync(head);
        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        Assert.True(metadata.Headers.CacheControl?.NoCache);
        Assert.NotNull(metadata.Content.Headers.LastModified);
        Assert.Equal("", await metadata.Content.ReadAsStringAsync());
    }

    public async Task InitializeAsync()
    {
        WriteFile(Path.Join(WebRoot, ModuleEntry), ModuleSource);
        WriteFile(Path.Join(WebRoot, "_content", HostAssemblyId, ModuleEntry), ModuleSource);
        WriteFile(Path.Join(WebRoot, "studio", "index.html"), "<!doctype html>");
        WriteFile(Path.Join(WebRoot, "studio", "assets", "published.js.gz"), "compressed copy");
        WriteFile(PublishedManifest, """
            { "Version": 1, "ManifestType": "Publish", "Endpoints": [{
              "Route": "studio/assets/published.js", "AssetFile": "studio/assets/published.js.gz",
              "Selectors": [{ "Name": "Content-Encoding", "Value": "gzip", "Quality": "0.1" }],
              "ResponseHeaders": [{ "Name": "Content-Encoding", "Value": "gzip" }, { "Name": "Content-Length", "Value": "15" },
                { "Name": "Cache-Control", "Value": "max-age=3600, must-revalidate" },
                { "Name": "ETag", "Value": "\"published\"" }, { "Name": "Last-Modified", "Value": "Wed, 30 Dec 2026 10:00:00 GMT" }],
              "EndpointProperties": [] }] }
            """);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = HostAssemblyId,
            EnvironmentName = Environments.Production,
            ContentRootPath = _root,
            WebRootPath = WebRoot
        });
        builder.WebHost.UseTestServer();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["CShells:Shells:Default:Features:StudioApi"] = "true" });
        builder.AddElsaStudio(options => options.ShellsFile = null);
        _app = builder.Build();
        _app.UseElsaStudio();
        _app.MapElsaStudio();

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        File.Delete(PublishedManifest);

        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static void WriteFile(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

}
