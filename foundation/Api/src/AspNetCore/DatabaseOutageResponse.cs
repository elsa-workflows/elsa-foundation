using Elsa.Primitives.Exceptions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MinimalEndpoints;

namespace Elsa.Api.AspNetCore;

/// <summary>How Elsa answers a request that failed because the database was busy or could not be reached: with 503, never a 500.</summary>
/// <remarks>
/// <see cref="ElsaEndpointsServiceCollectionExtensions.AddElsaEndpoints"/> registers the answer for every endpoint whose owner has none of
/// its own. <see cref="UseDatabaseOutageResponse"/> gives it to the rest of a request, such as the sign-in check.
/// </remarks>
public static class DatabaseOutageResponse
{
    /// <summary>Answers 503 when anything after this in the pipeline fails because of a database outage. Any other failure passes through.</summary>
    /// <remarks>Call before the middleware that authenticates or runs shells, and after CORS, so a browser can read the answer.</remarks>
    public static IApplicationBuilder UseDatabaseOutageResponse(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (Exception failure) when (!context.Response.HasStarted && DatabaseFailures.IsTemporary(failure))
            {
                context.Response.Clear();
                await WriteAsync(context, failure);
            }
        });
    }

    /// <summary>
    /// Says whether to ask again. A POST can have been carried out before the connection was lost, and a second one can do the work twice, so
    /// only the other methods invite an automatic retry.
    /// </summary>
    /// <returns>The text for the caller.</returns>
    public static string AdviseOnRetry(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (HttpMethods.IsPost(context.Request.Method))
            return "The database is busy or unavailable. The request may have been carried out: check before you try again.";
        context.Response.Headers.RetryAfter = "1";
        return "The database is busy or unavailable. Try again.";
    }

    internal static Task WriteAsync(HttpContext context, Exception failure)
    {
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseOutageResponse))
            .LogWarning(failure, "The database was unavailable or too slow for {Method} {Path}", context.Request.Method, context.Request.Path);
        return new ElsaFallbackEndpointProblemWriter().WriteAsync(context, EndpointProblem.General(StatusCodes.Status503ServiceUnavailable, AdviseOnRetry(context)));
    }
}

/// <summary>Answers a database outage for every endpoint, after the renderers of its owner and before any exception is translated.</summary>
internal sealed class DatabaseOutageRenderer : IEndpointFaultRenderer
{
    public async ValueTask<bool> TryWriteAsync(HttpContext context, Exception exception)
    {
        if (!DatabaseFailures.IsTemporary(exception)) return false;
        await DatabaseOutageResponse.WriteAsync(context, exception);
        return true;
    }
}
