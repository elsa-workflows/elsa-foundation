using System.Security.Claims;
using CShells.Features;
using CShells.Features.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Foundation.Identity.Tests;

/// <summary>Named authorization policies that an operator writes in the settings of a host.</summary>
public sealed class ConfiguredAuthorizationPolicyTests
{
    [Theory]
    [InlineData(true, "sales", "clerk", true)]
    [InlineData(true, "finance", "manager", true)]
    [InlineData(true, "sales", "guest", false)]
    [InlineData(true, "warehouse", "clerk", false)]
    [InlineData(false, "sales", "clerk", false)]
    public async Task A_policy_permits_a_signed_in_caller_with_one_of_its_roles_and_every_claim(
        bool signedIn, string department, string role, bool permitted)
    {
        await using var services = Configure("""
            [{ "Name": "orders", "Roles": ["clerk", "manager"], "Claims": [
                { "Type": "department", "Values": ["sales", "finance"] }, { "Type": "country", "Values": ["NL"] }] }]
            """);
        var caller = new ClaimsPrincipal(new ClaimsIdentity(
            [new("department", department), new("country", "NL"), new(ClaimTypes.Role, role)], signedIn ? "test" : null));

        var result = await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(caller, null, "orders");

        Assert.Equal(permitted, result.Succeeded);
    }

    [Theory]
    [InlineData("""[{ "Roles": ["clerk"] }]""", "has no Name")]
    [InlineData("""[{ "Name": "orders" }]""", "requires no role and no claim")]
    [InlineData("""[{ "Name": "orders", "Roles": [""] }]""", "an empty role")]
    [InlineData("""[{ "Name": "orders", "Claims": [{ "Type": "department", "Values": null }] }]""", "no Values for claim 'department'")]
    [InlineData("""[{ "Name": "orders", "Claims": [{ "Values": ["sales"] }] }]""", "a claim without a Type")]
    [InlineData("""[{ "Name": "orders", "Claims": [{ "Type": "department" }] }]""", "no Values for claim 'department'")]
    [InlineData("""[{ "Name": "orders", "Claims": [{ "Type": "department", "Values": [" "] }] }]""", "an empty value for claim 'department'")]
    [InlineData("""[{ "Name": "orders", "Roles": ["clerk"] }, { "Name": "Orders", "Roles": ["guest"] }]""", "more than once")]
    [InlineData("""[{ "Name": "Elsa.Permission:orders:read", "Roles": ["clerk"] }]""", "is reserved")]
    public void A_shell_does_not_start_with_a_policy_that_does_not_say_who_is_permitted(string settings, string reason)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Configure(settings));

        Assert.Contains(reason, failure.Message, StringComparison.Ordinal);
    }

    // .NET ignores what it cannot bind. The valid half of these policies would then permit more callers than the operator wrote.
    [Theory]
    [InlineData(""" "Claims": [{ "Type": "department", "Values": ["sales"] }], "Roles": "clerk" """)]
    [InlineData(""" "Claims": [{ "Type": "department", "Values": ["sales"] }], "Roles": [{ "Name": "clerk" }] """)]
    [InlineData(""" "Claims": [{ "Type": "department", "Values": ["sales"] }], "Role": ["clerk"] """)]
    [InlineData(""" "Roles": ["clerk"], "Claims": [{ "Type": "country", "Values": "NL" }] """)]
    [InlineData(""" "Roles": ["clerk"], "Claims": { "country": "NL" } """)]
    [InlineData(""" "Roles": ["clerk"], "Claims": ["country"] """)]
    public void A_shell_does_not_start_with_a_requirement_that_it_cannot_read(string requirements)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Configure($$"""[{ "Name": "orders", {{requirements}} }]"""));

        Assert.Contains("'Identity:AuthorizationPolicies:0' is not valid", failure.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Configure(string settings)
    {
        using var json = new MemoryStream(System.Text.Encoding.UTF8.GetBytes($$"""{ "Identity": { "AuthorizationPolicies": {{settings}} } }"""));
        var feature = new FoundationIdentityAbstractionsFeature();
        new FeatureConfigurationBinder(new ConfigurationBuilder().AddJsonStream(json).Build(), new DataAnnotationsFeatureConfigurationValidator(),
            NullLogger<FeatureConfigurationBinder>.Instance).BindAndConfigure(feature, "Identity");
        var services = new ServiceCollection();
        services.AddLogging();
        feature.ConfigureServices(services);
        return services.BuildServiceProvider();
    }
}
