using CShells.Lifecycle;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Endpoints;
using Microsoft.Extensions.Configuration;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Models;
using Elsa.Foundation.Identity.AspNetCoreIdentity.PasswordSignIn;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Seeding;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Services;
using Elsa.Persistence.Core.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.Extensions;

public static class AspNetCoreIdentityServiceCollectionExtensions
{
    /// <summary>
    /// Registers the provider-neutral ASP.NET Core Identity substrate: the Elsa IAM contracts, the
    /// user/role managers, the Elsa principal factory, the first-party sign-in service, and the local
    /// authentication provider module.
    /// </summary>
    /// <remarks>
    /// A concrete persistence integration supplies the ASP.NET Core Identity core services, cookie scheme,
    /// durable Elsa IAM stores, and optional administrator seeding, and is composed through that
    /// module's own registration extension.
    /// </remarks>
    public static IServiceCollection AddFoundationAspNetCoreIdentity(this IServiceCollection services, Action<AspNetCoreIdentityOptions>? configure = null)
    {
        services.AddFoundationIdentityAbstractions();
        services.AddNormalizedAuthenticationType("Elsa.Foundation.Identity");
        services.AddPersistenceCore();

        if (configure is not null)
            services.Configure(configure);

        services.AddOptions<AspNetCoreIdentityOptions>().Validate(options => options.MinimumPasswordLength is >= 6 and <= 128,
            "The minimum password length must be from 6 to 128.");
        services.AddOptions<LoginPageOptions>().Configure<IConfiguration>((options, configuration) =>
            configuration.GetSection("Identity:Login").Bind(options));
        services.AddHttpContextAccessor();

        // CSRF protection for the HTML login form: the GET page embeds an antiforgery token which the POST
        // validates for form posts (JSON API callers are unaffected — they never carry the field/cookie).
        services.AddAntiforgery(options => options.FormFieldName = AspNetCoreIdentityDefaults.AntiforgeryFieldName);

        services.TryAddSingleton<IUserStore, InMemoryIdentityStore>();
        services.TryAddSingleton<IRoleStore>(sp => (InMemoryIdentityStore)sp.GetRequiredService<IUserStore>());
        services.TryAddSingleton<IExternalIdentityStore>(sp => (InMemoryIdentityStore)sp.GetRequiredService<IUserStore>());
        services.TryAddSingleton<ITenantMembershipStore>(sp => (InMemoryIdentityStore)sp.GetRequiredService<IUserStore>());

        services.TryAddScoped<IUserManager, AspNetCoreIdentityUserManager>();
        services.TryAddScoped<IRoleManager, AspNetCoreIdentityRoleManager>();
        services.TryAddScoped<IPrincipalFactory, AspNetCoreIdentityPrincipalFactory>();
        services.UseCurrentSubjectPermissionAuthorizerProvider<AspNetCoreIdentitySubjectAuthorizer>();
        services.UseUserTokenEligibilityProvider<AspNetCoreIdentityUserTokenEligibility>();
        services.TryAddScoped<IAuthSessionService, DefaultAuthSessionService>();
        services.TryAddScoped<IIdentitySignInService, AspNetCoreIdentitySignInService>();
        services.TryAddScoped<IdentitySeedCoordinator>();

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthenticationProviderModule, AspNetCoreIdentityAuthenticationProviderModule>());

        if (services.All(descriptor => descriptor.ServiceType != typeof(UnknownRoleGrantReporter)))
        {
            services.AddSingleton<UnknownRoleGrantReporter>();
            services.AddHostedService(sp => sp.GetRequiredService<UnknownRoleGrantReporter>());
            services.AddSingleton<IShellInitializer>(sp => sp.GetRequiredService<UnknownRoleGrantReporter>());
            services.AddHostedService<PasswordSignInOffReporter>();
            // In a shell after the seeders, because a connection isn't ready until the roles it gives exist.
            services.AddShellInitializer<PasswordSignInOffReporter>(LifecyclePhase.Start, 0);
        }

        return services;
    }

    /// <summary>
    /// Adds ASP.NET Core Identity core (user/role managers, sign-in manager, default token providers), the
    /// Elsa claims-principal factory as ASP.NET Core's <see cref="IUserClaimsPrincipalFactory{TUser}"/>, and
    /// the first-party cookie scheme. Store registration is left to the caller via the returned
    /// <see cref="IdentityBuilder"/>.
    /// </summary>
    /// <param name="isDevelopmentOrDemo">
    /// When <c>false</c> (production), the sign-in cookie is marked <see cref="CookieSecurePolicy.Always"/> so
    /// it is only ever sent over HTTPS. Under development/demo it relaxes to
    /// <see cref="CookieSecurePolicy.SameAsRequest"/> so a plain-HTTP local host can still establish a session.
    /// </param>
    public static IdentityBuilder AddIdentityCoreServices(this IServiceCollection services, bool isDevelopmentOrDemo = false)
    {
        services.AddNormalizedAuthenticationType(AspNetCoreIdentityDefaults.CookieScheme);
        services.EnsureReplacementContract<ICanonicalUserSignInService, AspNetCoreIdentityCanonicalSignInService>();

        var builder = services
            .AddIdentityCore<AspNetCoreIdentityUser>(options => options.User.RequireUniqueEmail = false)
            .AddRoles<IdentityRole>()
            .AddSignInManager()
            .AddDefaultTokenProviders();

        services.AddOptions<IdentityOptions>().Configure<IOptions<AspNetCoreIdentityOptions>>((identity, options) =>
            identity.Password.RequiredLength = options.Value.MinimumPasswordLength);
        services.AddScoped<IUserClaimsPrincipalFactory<AspNetCoreIdentityUser>, AspNetCoreIdentityUserClaimsPrincipalFactory>();

        services
            .AddAuthentication()
            .AddCookie(AspNetCoreIdentityDefaults.CookieScheme, options =>
            {
                options.LoginPath = "/" + AspNetCoreIdentityDefaults.LoginRoute;
                options.Cookie.Name = AspNetCoreIdentityDefaults.CookieScheme;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                // Secure by default: the session cookie must not travel over plain HTTP in production. Only a
                // development/demo host (which may run on http://localhost) relaxes to SameAsRequest.
                options.Cookie.SecurePolicy = isDevelopmentOrDemo
                    ? CookieSecurePolicy.SameAsRequest
                    : CookieSecurePolicy.Always;
                options.SlidingExpiration = true;
            });

        return builder;
    }
}
