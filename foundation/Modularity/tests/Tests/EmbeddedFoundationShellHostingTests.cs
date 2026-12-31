using System.Net;
using System.Reflection;
using System.Security.Claims;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using CShells.Nuplane;
using Elsa.Foundation.Hosting;
using Elsa.Modularity.Core.Models;
using Elsa.Modularity.EntityFrameworkCore.Extensions;
using Elsa.Persistence.Schema;
using Elsa.Workbench;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Modularity.Tests;

public sealed class EmbeddedFoundationShellHostingTests
{
    [Fact]
    public async Task Workbench_registration_order_preserves_EF_preparation_and_guards_a_restart_only_shell()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["CShells:Shells:restart-guard:Name"] = "restart-guard";
        var efDiscovery = new ReplacedAssemblyProbe();
        builder.AddNuplaneHostIntegration();
        builder.Services.AddSingleton<ISupersededAssemblySource>(efDiscovery);
        builder.Services.AddEfPersistenceResources(builder.Configuration, typeof(WorkbenchEfToolingShellDefaults).Assembly);
        builder.AddFoundationShellHosting(shells => shells
            .WithAssemblyContaining<RestartRequiredProbeFeature>()
            .ConfigureAllShells(shell => shell.WithFeature<RestartRequiredProbeFeature>()));

        await using var app = builder.Build();
        Assert.Single(app.Services.GetServices<IShellSettingsPreparer>());
        var registry = app.Services.GetRequiredService<IShellRegistry>();
        var first = await registry.GetOrActivateAsync("restart-guard");
        try
        {
            Assert.Equal(1, efDiscovery.ReplacedReads);
            var replacement = await registry.ReloadAsync("restart-guard");
            Assert.Contains("requires a host restart", replacement.Error?.ToString(), StringComparison.Ordinal);
            Assert.Same(first, registry.GetActive("restart-guard"));
            Assert.Equal(1, efDiscovery.ReplacedReads);
        }
        finally
        {
            await registry.DrainAsync(first);
        }
    }

    [Fact]
    public async Task A_shell_stays_as_it_is_while_a_settings_file_cannot_be_read()
    {
        var settings = Path.Join(Path.GetTempPath(), $"elsa-shells-{Guid.NewGuid():N}.json");
        const string valid = """{ "CShells": { "Shells": { "guarded": { "Name": "guarded" } } } }""";
        await File.WriteAllTextAsync(settings, valid);
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddJsonFile(settings, optional: false, reloadOnChange: false);
            // The rest of the shell's settings comes from elsewhere, so an emptied file alone would not stop a reload.
            builder.Configuration["CShells:Shells:guarded:Name"] = "guarded";
            builder.AddNuplaneHostIntegration();
            builder.AddFoundationShellHosting();
            await using var app = builder.Build();
            var registry = app.Services.GetRequiredService<IShellRegistry>();
            var first = await registry.GetOrActivateAsync("guarded");

            await File.WriteAllTextAsync(settings, valid[..20]);
            var refused = await registry.ReloadAsync("guarded");
            Assert.Contains(nameof(InvalidDataException), refused.Error?.ToString(), StringComparison.Ordinal);
            Assert.Same(first, registry.GetActive("guarded"));

            // The configuration lost the file's settings, as after a half-written file, and has not seen the repaired file yet.
            await File.WriteAllTextAsync(settings, "{}");
            ((IConfigurationRoot)app.Configuration).Reload();
            await File.WriteAllTextAsync(settings, valid);
            var unloaded = await registry.ReloadAsync("guarded");
            Assert.EndsWith("Retry activation or reload.", unloaded.Error?.Message, StringComparison.Ordinal);
            Assert.Same(first, registry.GetActive("guarded"));

            Assert.Null((await registry.ReloadAsync("guarded")).Error);
            await registry.DrainAsync(registry.GetActive("guarded")!);
        }
        finally
        {
            File.Delete(settings);
        }
    }

    [Fact]
    public async Task Existing_app_keeps_its_routes_and_authentication_when_opting_into_shell_startup()
    {
        var contentRoot = Directory.CreateTempSubdirectory("elsa-embedded-host-");
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = contentRoot.FullName });
            builder.WebHost.UseTestServer();
            builder.Configuration["CShells:Shells:embedded:Name"] = "embedded";
            builder.Configuration["Nuplane:Setup:StateFilePath"] = Path.Join(contentRoot.FullName, "state.json");
            builder.Configuration["Nuplane:Loading:Enabled"] = "true";
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder.Services.AddAuthentication("existing-app").AddCookie("existing-app", options =>
            {
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
            });
            builder.Services.AddAuthorization();

            builder.AddFoundationNuplane();
            builder.AddFoundationShellHosting();

            await using var app = builder.Build();
            app.MapGet("/existing", (ClaimsPrincipal user) => user.Identity!.Name).RequireAuthorization();
            app.MapPost("/test-sign-in", (HttpContext context) => context.SignInAsync("existing-app",
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "existing user")], "existing-app"))));
            await app.StartAsync();

            var registry = Assert.IsAssignableFrom<ISettledShellRegistry>(app.Services.GetRequiredService<IShellRegistry>());
            Assert.NotNull(registry.GetSettledActive("embedded"));
            var profile = app.Services.GetRequiredService<IOptionsMonitor<NuplaneIntegrationOptions>>().CurrentValue;
            Assert.True(profile.Enabled);
            Assert.True(profile.AutoReload);
            Assert.Equal(NuplaneRefreshTrigger.ChangedOrPending, profile.RefreshTrigger);

            using var client = app.GetTestClient();
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/health/ready")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/_module-management/reconcile", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/existing")).StatusCode);
            using var signIn = await client.PostAsync("/test-sign-in", null);
            signIn.EnsureSuccessStatusCode();
            client.DefaultRequestHeaders.Add("Cookie", Assert.Single(signIn.Headers.GetValues("Set-Cookie")).Split(';')[0]);
            Assert.Equal("existing user", await client.GetStringAsync("/existing"));
        }
        finally
        {
            contentRoot.Delete(recursive: true);
        }
    }

    [ShellFeature("test-restart-required-probe")]
    public sealed class RestartRequiredProbeFeature : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services) =>
            services.AddSingleton(new ShellRestartRequirement("test-restart-required-probe"));
    }

    private sealed class ReplacedAssemblyProbe : ISupersededAssemblySource
    {
        public int ReplacedReads { get; private set; }

        public ValueTask<IReadOnlySet<Assembly>> GetReplacedAsync(CancellationToken cancellationToken = default)
        {
            ReplacedReads++;
            return GetRetiredAsync(cancellationToken);
        }

        public ValueTask<IReadOnlySet<Assembly>> GetRetiredAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlySet<Assembly>>(new HashSet<Assembly>());
    }
}
