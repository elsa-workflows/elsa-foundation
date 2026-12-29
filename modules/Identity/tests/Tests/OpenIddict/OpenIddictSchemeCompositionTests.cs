using System.Security.Cryptography;
using Elsa.Foundation.Identity.AspNetCoreIdentity;
using Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore.Authentication;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.OpenIddict;
using Elsa.Foundation.Identity.Tests.OpenIddict.VendorStore;
using Elsa.Foundation.Identity.OpenIddict.Extensions;
using Elsa.Foundation.Identity.Oidc;
using Elsa.Foundation.Identity.Oidc.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Validation.AspNetCore;

namespace Elsa.Foundation.Identity.Tests.OpenIddict;

/// <summary>
/// Scheme registration and composition — the validation handler and selector scheme are registered, the
/// selector becomes the default authenticate/challenge scheme deterministically regardless of feature
/// registration order relative to the OIDC module, and per-request scheme selection routes by request shape
/// (local bearer / external bearer / cookie / anonymous).
/// </summary>
public sealed class OpenIddictSchemeCompositionTests : IAsyncDisposable
{
    private readonly OpenIddictIdentityFixture _fixture = new();

    // Kept beside the composition test: asserts what the composite must not register (vendor persistence and lifecycle).
    [Fact]
    public void Behavior_composite_does_not_register_vendor_persistence_or_lifecycle_ownership()
    {
        var services = new ServiceCollection();

        services.AddFoundationIdentityOpenIddict(options => options.IsDevelopmentOrDemo = true);

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(OpenIddictIdentityDbContext));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(DbContextOptions<OpenIddictIdentityDbContext>));
        Assert.DoesNotContain(services, descriptor => descriptor.ImplementationType == typeof(OpenIddictIdentityStoreInitializer));
    }

    [Fact]
    public async Task Registers_The_Validation_Handler_And_Selector_Schemes()
    {
        var schemes = await _fixture.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();

        Assert.Contains(schemes, x => x.Name == OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        Assert.Contains(schemes, x => x.Name == OpenIddictIdentityDefaults.SelectorScheme);
    }

    // Kept beside the composition test: resolves without shells or server wiring, which the composition test never exercises.
    [Fact]
    public void Feature_Registers_Cleanly_Without_Shells_Or_Server_Wiring()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOpenIddictVendorForTests(
            builder => builder.UseInMemoryDatabase($"openiddict-{Guid.NewGuid():n}"));
        new OpenIddictIdentityFeature { IsDevelopmentOrDemo = true }.ConfigureServices(services);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ITokenService>());
        Assert.IsType<OpenIddictTokenService>(scope.ServiceProvider.GetRequiredService<ITokenService>());
    }

    // Kept beside the composition test: ordering, the selector stays the default in either registration order.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selector_Becomes_Default_Scheme_Regardless_Of_Oidc_Registration_Order(bool oidcFirst)
    {
        var services = new ServiceCollection();
        services.AddLogging();

        if (oidcFirst)
        {
            services.AddFoundationIdentityOidc();
            AddOpenIddict(services);
        }
        else
        {
            AddOpenIddict(services);
            services.AddFoundationIdentityOidc();
        }

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;

        Assert.Equal(OpenIddictIdentityDefaults.SelectorScheme, options.DefaultAuthenticateScheme);
        Assert.Equal(OpenIddictIdentityDefaults.SelectorScheme, options.DefaultChallengeScheme);

        static void AddOpenIddict(IServiceCollection services)
        {
            services.AddOpenIddictVendorForTests(
                builder => builder.UseInMemoryDatabase($"openiddict-{Guid.NewGuid():n}"));
            services.AddFoundationIdentityOpenIddict(options => options.IsDevelopmentOrDemo = true);
        }
    }

    // Kept beside the composition test: ordering, the selector stays the default authenticate scheme in either registration order.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selector_Becomes_Default_Authenticate_Scheme_Regardless_Of_Identity_Cookie_Registration_Order(bool cookieDefaultFirst)
    {
        // The ASP.NET Core Identity module defaults authentication to its cookie; without the selector taking over,
        // bearer tokens never authenticate the ambient user and every first-party bearer client is anonymous.
        var services = new ServiceCollection();
        services.AddLogging();

        if (cookieDefaultFirst)
        {
            AddCookieDefault(services);
            AddOpenIddict(services);
        }
        else
        {
            AddOpenIddict(services);
            AddCookieDefault(services);
        }

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;

        Assert.Equal(OpenIddictIdentityDefaults.SelectorScheme, options.DefaultAuthenticateScheme);
        Assert.Equal(OpenIddictIdentityDefaults.SelectorScheme, options.DefaultChallengeScheme);
        Assert.Equal(AspNetCoreIdentityDefaults.CookieScheme, options.DefaultSignInScheme);

        static void AddCookieDefault(IServiceCollection services) =>
            services.AddSingleton<IConfigureOptions<AuthenticationOptions>, ConfigureEfCoreIdentityDefaultAuthenticationSchemes>();

        static void AddOpenIddict(IServiceCollection services)
        {
            services.AddOpenIddictVendorForTests(
                builder => builder.UseInMemoryDatabase($"openiddict-{Guid.NewGuid():n}"));
            services.AddFoundationIdentityOpenIddict(options => options.IsDevelopmentOrDemo = true);
        }
    }

    [Fact]
    public async Task Selector_Routes_Local_Bearer_Tokens_To_The_Validation_Handler()
    {
        var issued = await _fixture.IssueAsync();
        var context = CreateContext(_fixture.Services, authorization: $"Bearer {issued.AccessToken}");

        Assert.Equal(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, OpenIddictSchemeSelector.SelectScheme(context));
    }

    [Fact]
    public void Selector_Routes_Opaque_Bearer_Tokens_To_The_Validation_Handler()
    {
        var context = CreateContext(_fixture.Services, authorization: "Bearer not-a-jwt");

        Assert.Equal(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, OpenIddictSchemeSelector.SelectScheme(context));
    }

    [Fact]
    public void Selector_Routes_Foreign_Bearer_Tokens_To_The_External_Scheme_When_Registered()
    {
        // A container where the external JwtBearer scheme (OIDC module default name) exists.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFoundationIdentityOidc();
        services.AddOpenIddictVendorForTests(
            builder => builder.UseInMemoryDatabase($"openiddict-{Guid.NewGuid():n}"));
        services.AddFoundationIdentityOpenIddict(options => options.IsDevelopmentOrDemo = true);
        using var provider = services.BuildServiceProvider();

        var context = CreateContext(provider, authorization: $"Bearer {CreateForeignJwt()}");

        Assert.Equal(new OidcAuthenticationOptions().JwtBearerScheme, OpenIddictSchemeSelector.SelectScheme(context));

        // The header wins over a token in the query.
        context.Request.QueryString = new("?access_token=not-a-jwt");
        Assert.Equal(new OidcAuthenticationOptions().JwtBearerScheme, OpenIddictSchemeSelector.SelectScheme(context));
    }

    [Fact]
    public void Selector_Routes_Foreign_Bearer_Tokens_To_The_Validation_Handler_When_No_External_Scheme_Exists()
    {
        var context = CreateContext(_fixture.Services, authorization: $"Bearer {CreateForeignJwt()}");

        Assert.Equal(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, OpenIddictSchemeSelector.SelectScheme(context));
    }

    // A browser's WebSocket carries the token in the query and the cookie beside it.
    [Theory]
    [InlineData("", "Elsa.Identity.Cookie")]
    [InlineData("?access_token=", "Elsa.Identity.Cookie")]
    [InlineData("?access_token=not-a-jwt", OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)]
    public void Selector_Routes_Cookie_Requests_To_The_Interactive_Scheme_Unless_They_Carry_A_Token(string query, string expectedScheme)
    {
        // A container where the identity cookie scheme (ASP.NET Core Identity module name) exists.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication().AddCookie("Elsa.Identity.Cookie");
        services.AddOpenIddictVendorForTests(
            builder => builder.UseInMemoryDatabase($"openiddict-{Guid.NewGuid():n}"));
        services.AddFoundationIdentityOpenIddict(options => options.IsDevelopmentOrDemo = true);
        using var provider = services.BuildServiceProvider();

        var context = CreateContext(provider, cookie: "Elsa.Identity.Cookie=session-value");
        context.Request.QueryString = new(query);

        Assert.Equal(expectedScheme, OpenIddictSchemeSelector.SelectScheme(context));
    }

    [Fact]
    public void Selector_Routes_Anonymous_Requests_To_The_Validation_Handler_For_A_Clean_401()
    {
        var context = CreateContext(_fixture.Services);

        Assert.Equal(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, OpenIddictSchemeSelector.SelectScheme(context));
    }

    private static DefaultHttpContext CreateContext(IServiceProvider services, string? authorization = null, string? cookie = null)
    {
        var context = new DefaultHttpContext { RequestServices = services };

        if (authorization is not null)
            context.Request.Headers.Authorization = authorization;

        if (cookie is not null)
            context.Request.Headers.Cookie = cookie;

        return context;
    }

    private static string CreateForeignJwt() =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "https://some-external-idp.example.com/",
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)), SecurityAlgorithms.HmacSha256)
        });

    public async ValueTask DisposeAsync() => await _fixture.DisposeAsync();
}
