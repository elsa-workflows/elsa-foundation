using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.Configuration;

namespace ApiActivities;

/// <summary>Reads the secrets that workflows name from the app's configuration, under Secrets.</summary>
public sealed class ConfiguredSecrets(IConfiguration configuration) : IRuntimeSecretResolver
{
    public ValueTask<RuntimeSecretResolution> ResolveAsync(RuntimeSecretResolutionRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(configuration[$"Secrets:{request.Reference.Name}"] is { } value
            ? RuntimeSecretResolution.Success(value)
            : RuntimeSecretResolution.Failure("NotFound", isRetryable: false));
}
