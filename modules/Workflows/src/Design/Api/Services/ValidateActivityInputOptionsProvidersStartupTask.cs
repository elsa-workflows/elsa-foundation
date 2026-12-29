using Elsa.Tasks.Core;

namespace Elsa.Workflows.Design.Api.Services;

/// <summary>
/// Forces construction of the provider registry during shell startup so duplicate keys fail composition
/// before the first options request.
/// </summary>
internal sealed class ValidateActivityInputOptionsProvidersStartupTask : IStartupTask
{
    public ValidateActivityInputOptionsProvidersStartupTask(IActivityInputOptionsProviderResolver _)
    {
    }

    public Task ExecuteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
