using System.Net;
using System.Text.Json;
using Elsa.Foundation.Identity.AspNetCoreIdentity;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Services;
using Elsa.Foundation.Identity.Core.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Foundation.Identity.Tests.ManagedOidc;

public sealed class LocalSignInAuditHttpTests : ExternalAuthenticationHttpTestBase
{
    [Fact]
    public async Task Each_password_sign_in_is_recorded_without_what_was_typed()
    {
        const string typed = "typed-private-canary";
        var events = new CapturedSecurityEvents();
        await using var host = await HttpHost.Start(services => services.AddSingleton<IAuditEventSink>(events));
        using var browser = host.Browser();

        await SignIn(TestAdmin.UserName, typed);
        await SignIn(typed, TestAdmin.Password);
        await SignIn(TestAdmin.UserName, TestAdmin.Password, csrf: typed);
        await host.LoginAdministrator(browser);

        var user = (await Session(browser)).Subject!;
        Assert.Equal(
            [
                (AuditEventOutcome.Denied, "anonymous", user, "wrong-password"),
                (AuditEventOutcome.Denied, "anonymous", "unknown", "unknown-user"),
                (AuditEventOutcome.Denied, "anonymous", "unknown", "antiforgery-refused"),
                (AuditEventOutcome.Success, user, user, "signed-in")
            ],
            events.Items.Select(item => (item.Outcome, item.Actor, item.Target, item.Detail["Result"])));
        Assert.All(events.Items, item => Assert.Equal((AuditEventCategory.Authentication, "signin.complete"), (item.Category, item.Action)));
        var serialized = JsonSerializer.Serialize(events.Items);
        Assert.DoesNotContain(typed, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(TestAdmin.Password, serialized, StringComparison.Ordinal);

        async Task SignIn(string userName, string password, string? csrf = null)
        {
            using var response = await browser.PostAsync("_elsa/identity/login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [AspNetCoreIdentityDefaults.AntiforgeryFieldName] = csrf ?? await host.Csrf(browser),
                ["username"] = userName, ["password"] = password, ["returnUrl"] = "/backend/resource"
            }));
        }
    }

    [Fact]
    public async Task A_sink_that_fails_does_not_stop_the_sign_in()
    {
        await using var host = await HttpHost.Start(services =>
            services.AddSingleton<IAuditEventSink>(new CapturedSecurityEvents { Throw = true }));
        using var browser = host.Browser();

        await host.LoginAdministrator(browser);
    }

    [Fact]
    public async Task A_sign_in_the_host_could_not_finish_is_recorded_as_a_failure()
    {
        var events = new CapturedSecurityEvents();
        await using var host = await HttpHost.Start(services => services.AddSingleton<IAuditEventSink>(events)
            .AddScoped<IIdentitySignInService, UnavailableSignIn>());
        using var browser = host.Browser();

        using var response = await browser.PostAsync("_elsa/identity/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            [AspNetCoreIdentityDefaults.AntiforgeryFieldName] = await host.Csrf(browser), ["username"] = "someone", ["password"] = "something"
        }));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var failed = Assert.Single(events.Items);
        Assert.Equal((AuditEventOutcome.Failure, "anonymous", "sign-in-unavailable"), (failed.Outcome, failed.Actor, failed.Detail["Result"]));
    }

    private sealed class UnavailableSignIn : IIdentitySignInService
    {
        public ValueTask<SignInOutcome> PasswordSignInAsync(string username, string password, string? tenantId, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("The database is not available.");
    }
}
