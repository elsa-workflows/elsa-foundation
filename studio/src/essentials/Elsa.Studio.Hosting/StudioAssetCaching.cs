using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.FileProviders;

namespace Elsa.Studio.Hosting;

/// <summary>
/// Module entry points (<c>module.js</c>, <c>module*.css</c>) and the shell's own bundles have stable, unhashed URLs,
/// while the chunks they import are content-hashed and deleted on every rebuild. Without a <c>Cache-Control</c>
/// header the browser reuses a heuristically cached entry point — even across a normal reload — and imports chunks
/// that no longer exist. Every static asset Studio serves — host files, the SPA document and Nuplane package assets —
/// is therefore marked <c>no-cache</c>: still cached, but revalidated (a cheap 304) before each reuse.
/// </summary>
internal static class StudioAssetCaching
{
    private static readonly StaticFileOptions RevalidatingStaticFiles = new()
    {
        OnPrepareResponse = context => ApplyRevalidation(context.Context.Response)
    };

    public static void ApplyRevalidation(HttpResponse response) => response.Headers.CacheControl = "no-cache";

    public static IApplicationBuilder UseStudioStaticFiles(this IApplicationBuilder app) => app.UseStaticFiles(RevalidatingStaticFiles);

    /// <summary>
    /// Serves the files a published app ships from the compressed copies that publishing made of them, also with
    /// <c>no-cache</c>. <see cref="UseStudioStaticFiles"/> serves every other file, such as a theme mounted into
    /// <c>wwwroot</c>, and all files of an app that was only built: its frontend can be rebuilt while it runs.
    /// </summary>
    public static void MapPublishedStudioFiles(this IEndpointRouteBuilder endpoints)
    {
        var environment = endpoints.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
        var manifest = Path.Join(AppContext.BaseDirectory, $"{environment.ApplicationName}.staticwebassets");
        // A build writes both manifests, a publish only the endpoints, and an app that isn't a web project neither.
        if (File.Exists($"{manifest}.endpoints.json") && !File.Exists($"{manifest}.runtime.json"))
            endpoints.MapStaticAssets().Add(endpoint => ServeLikeStudioStaticFiles(endpoint, environment.WebRootFileProvider));
    }

    // On its own, the endpoint lets a browser reuse images and fonts for an hour, and answers 200 without content when the
    // file is gone from wwwroot.
    private static void ServeLikeStudioStaticFiles(EndpointBuilder endpoint, IFileProvider files)
    {
        var send = endpoint.RequestDelegate!;
        var asset = endpoint.Metadata.OfType<StaticAssetDescriptor>().Single().AssetPath;
        endpoint.RequestDelegate = context =>
        {
            if (!files.GetFileInfo(asset).Exists)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            context.Response.OnStarting(() =>
            {
                ApplyRevalidation(context.Response);
                return Task.CompletedTask;
            });
            return send(context);
        };
    }

    public static IEndpointRouteBuilder MapStudioFallback(this IEndpointRouteBuilder endpoints, string indexFile)
    {
        endpoints.MapFallbackToFile(indexFile, RevalidatingStaticFiles);
        // Dotted opaque identities need an HTML navigation fallback without claiming static-file requests.
        endpoints.MapFallbackToFile("{*path:studioHtmlNavigation}", indexFile, RevalidatingStaticFiles);
        return endpoints;
    }
}
