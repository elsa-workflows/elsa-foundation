using CShells.Lifecycle;
using Elsa.Foundation.Identity.Core.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.PasswordSignIn;

/// <summary>
/// Warns at startup when password sign-in is off and no other sign-in method is configured completely. It does not
/// contact a provider, and it does not stop the host, because connections can also be managed while the host runs.
/// </summary>
internal sealed class PasswordSignInOffReporter(IOptions<AspNetCoreIdentityOptions> options, IServiceScopeFactory scopes,
    ILogger<PasswordSignInOffReporter> logger) : IShellInitializer, IHostedService
{
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (options.Value.Enabled) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var providers = await scope.ServiceProvider.GetRequiredService<IAuthenticationProviderResolver>().ListAsync(cancellationToken);
            if (!providers.Any(provider => provider.Challenge is not null))
                logger.LogWarning("Password sign-in is off and no other sign-in method is configured completely, so nobody can sign in. Configure an external connection, or set PasswordSignIn of FoundationIdentityAspNetCoreIdentity to true.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Password sign-in is off, and the other sign-in methods could not be checked.");
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => InitializeAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
