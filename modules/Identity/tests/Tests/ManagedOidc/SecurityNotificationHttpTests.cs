using System.Net;
using System.Text.Json;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Foundation.Identity.Tests.ManagedOidc;

public sealed class SecurityNotificationHttpTests : ExternalAuthenticationHttpTestBase
{
    [Fact]
    public async Task Provider_changes_admission_and_preview_emit_closed_redacted_notifications_without_preview_admission()
    {
        var events = new CapturedSecurityEvents();
        await using var host = await HttpHost.Start(services => services.AddSingleton<IAuditEventSink>(events));
        using var administrator = host.Browser(); using var browser = host.Browser();
        await host.LoginAdministrator(administrator);
        events.Items.Clear();
        var before = await host.Counts();
        var previewCallback = await host.StartAndAuthorize(administrator, purpose: "preview");
        using (var completed = await administrator.GetAsync(previewCallback)) Assert.Equal(HttpStatusCode.Found, completed.StatusCode);
        Assert.Equal(before, await host.Counts());
        var previewNotice = Assert.Single(events.Items);
        Assert.Equal("preview.complete", previewNotice.Action);
        Assert.Equal(AuditEventOutcome.Success, previewNotice.Outcome);
        Assert.DoesNotContain(events.Items, item => item.Action == "signin.admit");

        var callback = await host.StartAndAuthorize(browser);
        using (var completed = await browser.GetAsync(callback)) Assert.Equal(HttpStatusCode.Found, completed.StatusCode);
        Assert.Contains(events.Items, item => item.Category == AuditEventCategory.Authentication && item.Action == "signin.admit" && item.Outcome == AuditEventOutcome.Success);
        var signedIn = Assert.Single(events.Items, item => item.Action == "signin.complete");
        Assert.Equal((AuditEventOutcome.Success, (await Session(browser)).Subject, "company"), (signedIn.Outcome, signedIn.Actor, signedIn.Detail["Provider"]));

        var draft = host.Options.Connections[0] with { Id = "", Key = "audit-draft", Enabled = false, DisplayName = "display-name-private-canary" };
        var command = new ConnectionWrite(ConnectionChange.Create, null, draft);
        await ManagementChange(host, administrator, command);
        using (var stale = await ManagementPost(host, administrator, "/commands", command)) Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains(events.Items, item => item.Category == AuditEventCategory.IdentityChange && item.Action == "connection.create" && item.Outcome == AuditEventOutcome.Success);
        Assert.Contains(events.Items, item => item.Action == "connection.change" && item.Outcome == AuditEventOutcome.Denied);
        var serialized = JsonSerializer.Serialize(events.Items);
        foreach (var secret in new[] { "opaque-Subject", ControlledOidcServer.ClientSecret, "display-name-private-canary", "CredentialBinding", "id_token", "access_token" })
            Assert.DoesNotContain(secret, serialized, StringComparison.OrdinalIgnoreCase);
        Assert.All(events.Items, item => Assert.All(item.Detail.Keys, key => Assert.Contains(key, new[] { "Result", "Provider", "SessionId" })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_provider_callbacks_and_unbound_requests_emit_only_closed_outcomes(bool unbound)
    {
        var events = new CapturedSecurityEvents();
        await using var host = await HttpHost.Start(services => services.AddSingleton<IAuditEventSink>(events));
        using var browser = host.Browser();
        var callback = await host.StartAndAuthorize(browser);
        var query = QueryHelpers.ParseQuery(callback.Query);
        var failed = QueryHelpers.AddQueryString(callback.GetLeftPart(UriPartial.Path), new Dictionary<string, string?>
        {
            ["state"] = unbound ? "unbound-state-private-canary" : query["state"].ToString(),
            ["error"] = "access_denied", ["error_description"] = "upstream-error-private-canary"
        });
        using var response = await browser.GetAsync(failed);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var notice = Assert.Single(events.Items);
        Assert.Equal(AuditEventOutcome.Denied, notice.Outcome);
        Assert.Equal("signin.complete", notice.Action);
        Assert.Equal(unbound ? "request-refused" : "ProviderFailed", notice.Detail["Result"]);
        Assert.Equal("anonymous", notice.Actor);
        Assert.DoesNotContain("private-canary", JsonSerializer.Serialize(notice), StringComparison.Ordinal);
        Assert.Equal(0, host.Company.TokenRequests);
        Assert.Equal(1, (await host.Counts()).Users);
    }
}
