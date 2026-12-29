using Elsa.Api.AspNetCore;
using Elsa.Modularity.Core.Exceptions;
using Elsa.Primitives.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MinimalEndpoints;
using System.Text.Json;

namespace Elsa.Modularity.Api.Endpoints;

/// <summary>The owner's published legacy error envelope, written exactly as the mapper wrote it.</summary>
internal static class ModularityProblemWriting
{
    public static Task WriteLegacyErrorAsync(HttpContext context, string message, int statusCode) =>
        WriteLegacyErrorAsync(context, EndpointProblem.General(statusCode, message));

    public static Task WriteLegacyErrorAsync(HttpContext context, EndpointProblem problem)
    {
        context.Response.StatusCode = problem.StatusCode;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        var error = new ModularityError(
            new Dictionary<string, string[]>(problem.Errors),
            "One or more errors occurred!",
            problem.StatusCode);
        return context.Response.WriteAsync(
            JsonSerializer.Serialize(error, ModularityJsonContext.WireContext.ModularityError),
            context.RequestAborted);
    }
}

/// <summary>Publishes binder failures in the owner's legacy general-errors envelope.</summary>
internal sealed class ModularityProblemWriter : IEndpointProblemWriter
{
    public Task WriteAsync(HttpContext context, EndpointProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var message = problem.Errors.Values.SelectMany(messages => messages).FirstOrDefault() ?? "Unexpected error occurred";
        return ModularityProblemWriting.WriteLegacyErrorAsync(context, message, problem.StatusCode);
    }
}

/// <summary>Reproduces the apply operation's catch ladder over the owner's legacy envelope.</summary>
internal sealed class ModularityFaultRenderer : IEndpointFaultRenderer
{
    public async ValueTask<bool> TryWriteAsync(HttpContext context, Exception exception)
    {
        // The shared answer says that the database is away.
        if (DatabaseFailures.IsTemporary(exception))
            return false;

        switch (exception)
        {
            // The revision conflict derives from InvalidOperationException, so its arm goes first.
            case FeatureCatalogRevisionConflictException conflict:
                await ModularityProblemWriting.WriteLegacyErrorAsync(context, conflict.Message, StatusCodes.Status409Conflict);
                return true;
            // An activation guard's refusal is a conflict with the host's current state — a schema that is
            // behind, an engine that cannot bind — not a malformed request, so it is a 409 like the conflict
            // above and, deriving from InvalidOperationException too, ahead of that arm.
            case FeatureActivationRefusedException refused:
                await ModularityProblemWriting.WriteLegacyErrorAsync(context, refused.Message, StatusCodes.Status409Conflict);
                return true;
            // A write the database may not hold yet is a conflict too, carrying its code, family and
            // versions as further entries of the envelope's errors.
            case SchemaWriteRefusedException refusal:
                await ModularityProblemWriting.WriteLegacyErrorAsync(context, SchemaWriteRefusalProblem.For(refusal));
                return true;
            case ArgumentException argument:
                await ModularityProblemWriting.WriteLegacyErrorAsync(context, argument.Message, StatusCodes.Status400BadRequest);
                return true;
            case InvalidOperationException invalid:
                await ModularityProblemWriting.WriteLegacyErrorAsync(context, invalid.Message, StatusCodes.Status400BadRequest);
                return true;
            default:
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(ModularityApi))
                    .LogError(exception, "Unexpected error occurred when applying feature management changes.");
                await ModularityProblemWriting.WriteLegacyErrorAsync(context, "Unexpected error occurred", StatusCodes.Status500InternalServerError);
                return true;
        }
    }
}
