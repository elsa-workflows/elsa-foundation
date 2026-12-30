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
    /// Serves the files known when the app was built or published from the compressed copies the SDK made of them, also
    /// with <c>no-cache</c>. <see cref="UseStudioStaticFiles"/> serves every other file, such as a theme mounted into
    /// <c>wwwroot</c>, and all files of an app that isn't a web project and so has no asset manifest.
    /// </summary>
    public static void MapCompressedStudioFiles(this IEndpointRouteBuilder endpoints)
    {
        var application = endpoints.ServiceProvider.GetRequiredService<IHostEnvironment>().ApplicationName;
        if (File.Exists(Path.Join(AppContext.BaseDirectory, $"{application}.staticwebassets.endpoints.json")))
            endpoints.MapStaticAssets();
    }

    public static IEndpointRouteBuilder MapStudioFallback(this IEndpointRouteBuilder endpoints, string indexFile)
    {
        endpoints.MapFallbackToFile(indexFile, RevalidatingStaticFiles);
        // Dotted opaque identities need an HTML navigation fallback without claiming static-file requests.
        endpoints.MapFallbackToFile("{*path:studioHtmlNavigation}", indexFile, RevalidatingStaticFiles);
        return endpoints;
    }
}
