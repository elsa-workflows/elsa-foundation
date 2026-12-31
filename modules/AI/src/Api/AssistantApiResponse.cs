using Elsa.AI.Core;

namespace Elsa.AI.Api;

/// <summary>What every assistant endpoint answers: the data, or the error that says why there is none.</summary>
internal sealed record AssistantApiResponse<T>(T? Data, AssistantError? Error);

internal static class AssistantApiResponse
{
    public static AssistantApiResponse<T> Success<T>(T data) => new(data, null);
}
