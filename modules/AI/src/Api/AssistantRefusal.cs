using System.Globalization;
using Elsa.AI.Core;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;

namespace Elsa.AI.Api;

/// <summary>Ends a request with the assistant's own error envelope.</summary>
/// <param name="error">The error and its HTTP status.</param>
/// <param name="outcome">How the operation ended before, when it had already ended without success.</param>
internal sealed class AssistantRefusedException(AssistantError error, AssistantProposalExecutionResult? outcome = null) : Exception(error.Message)
{
    public AssistantError Error { get; } = error;
    public AssistantProposalExecutionResult? Outcome { get; } = outcome;
}

internal static class AssistantRefusal
{
    public static T ValueOrRefuse<T>(this AssistantResult<T> result) =>
        result.Succeeded ? result.Value! : throw new AssistantRefusedException(result.Error!);

    /// <summary>
    /// The error the session's owner gets for a failure: a refusal, a session that another process owns or this one lost during the
    /// call, or a session whose recorded state can't be read. Nothing was applied in any of them. Null for any other failure.
    /// </summary>
    public static AssistantError? Describe(Exception failure)
    {
        if (failure is AssistantRefusedException refused)
            return refused.Error;
        if (AssistantSessionOwnershipException.Find(failure) is { } ownership)
            return new(ownership.Code, ownership.Message, StatusCodes.Status409Conflict);
        return AssistantSessionUnavailableException.Find(failure) is { } unavailable
            ? new(AssistantSessionUnavailableException.Code, unavailable.Message, StatusCodes.Status409Conflict)
            : null;
    }
}

/// <summary>Writes a refusal as an error envelope, with a retry hint when another process owns the session.</summary>
internal sealed class AssistantRefusalRenderer : IEndpointFaultRenderer
{
    public async ValueTask<bool> TryWriteAsync(HttpContext context, Exception exception)
    {
        if (AssistantRefusal.Describe(exception) is not { } error)
            return false;
        if (AssistantSessionOwnershipException.Find(exception)?.RetryAt is { } retryAt)
        {
            var wait = retryAt - context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
            context.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }
        await Results.Json(new AssistantApiResponse<AssistantProposalExecutionResult>((exception as AssistantRefusedException)?.Outcome, error),
            AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult, "application/json", error.StatusCode).ExecuteAsync(context);
        return true;
    }
}
