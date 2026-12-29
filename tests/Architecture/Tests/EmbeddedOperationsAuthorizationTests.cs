using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Architecture.Tests.EmbeddedOperationsFixture;

namespace Elsa.Architecture.Tests;

public sealed class EmbeddedOperationsAuthorizationTests
{
    public static IEnumerable<object[]> Callers() =>
        from replacement in new[] { false, true }
        from status in new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound }
        select new object[] { replacement, status };

    [Theory]
    [MemberData(nameof(Callers))]
    public async Task Embedded_calls_are_protected_without_an_API(bool replacement, HttpStatusCode status)
    {
        var probe = CallerFor(status);
        await using var provider = CreateProvider(probe, replacement);
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        Assert.Null(services.GetService<RotationProbe>());
        Assert.Single(services.GetServices(Example.Contract));
        Assert.All(Example.PrivateTypes, type => Assert.Null(services.GetService(type)));

        Task<string> CallAsync() => Example.RotateAsync(services, Input);
        var failure = status switch
        {
            HttpStatusCode.Unauthorized => typeof(RotationUnauthenticatedException),
            HttpStatusCode.Forbidden => typeof(RotationDeniedException),
            HttpStatusCode.NotFound => typeof(RotationNotFoundException),
            _ => null
        };
        if (failure is null)
            Assert.Equal("v2", await CallAsync());
        else
            Assert.DoesNotContain(Input.Value, (await Assert.ThrowsAsync(failure, CallAsync)).ToString());

        AssertEffects(probe, replacement, status == HttpStatusCode.OK);
    }

    [Theory]
    [MemberData(nameof(Callers))]
    public async Task HTTP_uses_the_same_service_and_ignores_forged_grants_and_tenant_headers(bool replacement, HttpStatusCode status)
    {
        var probe = CallerFor(status);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (replacement)
            Example.Register(builder.Services, probe, RotationSelection.Replacement, feature: false);
        Example.Register(builder.Services, probe, RotationSelection.Default, feature: true);

        await using var application = builder.Build();
        Assert.Null(application.Services.GetService<RotationProbe>());
        application.MapPost("/rotate", RotateAsync);
        await application.StartAsync();
        using var client = application.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Granted-Permission", "secrets.rotate");
        client.DefaultRequestHeaders.Add("X-Tenant", "tenant-a");
        using var response = await client.PostAsJsonAsync("/rotate", Input);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(status == HttpStatusCode.OK ? """{"revision":"v2"}""" : "", body);
        AssertEffects(probe, replacement, status == HttpStatusCode.OK);
    }

    private static async Task<IResult> RotateAsync(RotationInput input, HttpContext context)
    {
        try
        {
            var revision = await Example.RotateAsync(context.RequestServices, input, context.RequestAborted);
            return Results.Ok(new { revision });
        }
        catch (RotationUnauthenticatedException) { return Results.Unauthorized(); }
        catch (RotationDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (RotationNotFoundException) { return Results.NotFound(); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task The_selected_implementation_wins_in_either_order(bool selectFirst, bool selectInFeature)
    {
        var services = new ServiceCollection();
        var probe = new RotationProbe();
        if (!selectFirst)
            Example.Register(services, probe, RotationSelection.Default, !selectInFeature);
        Example.Register(services, probe, RotationSelection.Replacement, selectInFeature);
        if (selectFirst)
            Example.Register(services, probe, RotationSelection.Default, !selectInFeature);

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        Assert.Single(scope.ServiceProvider.GetServices(Example.Contract));
        Assert.Equal("v2", await Example.RotateAsync(scope.ServiceProvider, Input));
        AssertEffects(probe, replacement: true, success: true);
    }

    [Theory]
    [InlineData(RotationSelection.Original, RotationSelection.Replacement, false)]
    [InlineData(RotationSelection.Replacement, RotationSelection.Original, false)]
    [InlineData(RotationSelection.Original, RotationSelection.Replacement, true)]
    [InlineData(RotationSelection.Replacement, RotationSelection.Original, true)]
    public void Competing_explicit_choices_are_rejected_across_feature_and_plain_DI(
        RotationSelection first, RotationSelection second, bool featureFirst)
    {
        var services = new ServiceCollection();
        var probe = new RotationProbe();
        Example.Register(services, probe, first, featureFirst);
        Assert.Throws<InvalidOperationException>(() => Example.Register(services, probe, second, !featureFirst));
        Assert.Single(services, descriptor => descriptor.ServiceType == Example.Contract);
    }

    [Fact]
    public void An_unsupported_choice_does_not_change_registration()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() => Example.Register(services, new RotationProbe(), (RotationSelection)99, feature: false));
        Assert.Empty(services);
    }

    private static RotationProbe CallerFor(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => new() { Subject = null },
        HttpStatusCode.Forbidden => new() { Permission = "secrets.read" },
        HttpStatusCode.NotFound => new() { Tenant = "tenant-b" },
        HttpStatusCode.OK => new(),
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static void AssertEffects(RotationProbe probe, bool replacement, bool success)
    {
        Assert.Equal(1, probe.Checks);
        Assert.Equal(success ? 1 : 0, probe.Invocations);
        Assert.Equal(success ? replacement ? "replacement" : "default" : null, probe.Implementation);
        Assert.Equal(success ? [Input.Id] : Array.Empty<string>(), probe.Writes);
        Assert.DoesNotContain(probe.Log, line => line.Contains(Input.Value, StringComparison.Ordinal));
    }
}
