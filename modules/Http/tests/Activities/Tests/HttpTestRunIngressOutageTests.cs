using System.Security.Claims;
using System.Text.Encodings.Web;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.TestRuns;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpTestRunIngressOutageTests
{
    /// <summary>The host turns a database outage into a 503. A 403 would say that the caller lacks permission.</summary>
    [Fact]
    public async Task An_outage_during_the_permission_check_is_not_answered_with_403()
    {
        // The permission check comes before the stores are used.
        var ingress = new HttpTestRunIngressMiddleware(null!, null!, null!, null!, Options.Create(new HttpEndpointOptions()), null!, TimeProvider.System);

        await Assert.ThrowsAsync<TimeoutException>(() => ingress.InvokeAsync(Request(new TimeoutException()), _ => Task.CompletedTask));
    }

    [Fact]
    public async Task An_outage_during_the_sign_in_check_is_not_answered_with_401()
    {
        var ingress = new HttpTestRunIngressMiddleware(null!, null!, null!, null!, Options.Create(new HttpEndpointOptions()), null!, TimeProvider.System);
        var context = Request(new TimeoutException());
        context.User = new ClaimsPrincipal();
        context.RequestServices = new ServiceCollection().AddLogging().AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, FailingSignIn>("Test", _ => { }).Services.BuildServiceProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ingress.InvokeAsync(context, _ => Task.CompletedTask));
    }

    [Fact]
    public async Task Any_other_failure_of_the_permission_check_is_a_403()
    {
        var ingress = new HttpTestRunIngressMiddleware(null!, null!, null!, null!, Options.Create(new HttpEndpointOptions()), null!, TimeProvider.System);
        var context = Request(new InvalidOperationException("A defect."));

        await ingress.InvokeAsync(context, _ => Task.CompletedTask);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    private static DefaultHttpContext Request(Exception failure) => new()
    {
        Request = { Method = "POST", Path = "/workflows/test-runs/run-1/http/orders" },
        User = new ClaimsPrincipal(new ClaimsIdentity("Test")),
        RequestServices = new ServiceCollection().AddSingleton<IPermissionAuthorizationService>(new FailingAuthorization(failure)).BuildServiceProvider()
    };

    /// <summary>The failure is wrapped the way Entity Framework does it.</summary>
    private sealed class FailingSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory loggers, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggers, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => throw new InvalidOperationException("No answer.", new TimeoutException());
    }

    private sealed class FailingAuthorization(Exception failure) : IPermissionAuthorizationService
    {
        public ValueTask<PermissionEvaluationResult> AuthorizeAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default) => throw failure;
    }
}
