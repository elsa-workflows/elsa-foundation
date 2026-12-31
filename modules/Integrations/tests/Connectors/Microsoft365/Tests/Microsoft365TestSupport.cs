using System.Net.Http.Headers;
using System.Text.Json;
using Elsa.Activities.Http.Connections;
using Elsa.Activities;
using Elsa.Integrations.Sdk.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Connectors.Microsoft365.Tests;

internal static class Microsoft365TestSupport
{
    public const string ConnectionName = "microsoft365";
    public const string Token = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.super-secret-access-token";
    public const string ClientSecret = "super-secret-client-secret-value";
    public const string GraphHost = "https://graph.microsoft.com/v1.0/";

    public static ConnectorHarness CreateHarness(Action<IServiceCollection>? configure = null)
    {
        var harness = ConnectorHarness.Create(configure: services =>
        {
            configure?.Invoke(services);
            services.AddMicrosoft365Connector();
        });
        harness.Connections.Add(ConnectionName, "Bearer", Token);
        return harness;
    }

    public static T Activity<T>(ConnectorHarness harness, Action<T>? configure = null) where T : class
    {
        var activity = ActivatorUtilities.CreateInstance<T>(harness.Services);
        SetConnection(activity);
        configure?.Invoke(activity);
        return activity;
    }

    public static ConnectionReference Reference() => new(ConnectionName, "http");

    public static JsonElement BodyJson(RecordedHttpRequest request)
    {
        Assert.False(string.IsNullOrWhiteSpace(request.Body));
        return JsonDocument.Parse(request.Body!).RootElement.Clone();
    }

    public static void AssertBearer(RecordedHttpRequest request)
    {
        Assert.Equal(new AuthenticationHeaderValue("Bearer", Token), request.Authorization);
    }

    public static void AssertGraph(RecordedHttpRequest request, HttpMethod method, string relativePath)
    {
        Assert.Equal(method, request.Method);
        Assert.Equal($"{GraphHost}{relativePath}", request.RequestUri?.ToString());
        AssertBearer(request);
    }

    public static void AssertConflictBehavior(RecordedHttpRequest request, string expected)
    {
        Assert.NotNull(request.RequestUri);
        var query = Uri.UnescapeDataString(request.RequestUri.Query);
        Assert.Contains("@microsoft.graph.conflictBehavior=" + expected, query, StringComparison.Ordinal);
    }

    public static string GraphError(string code, string message, string? extraJson = null)
    {
        var error = extraJson is null
            ? $"{{\"code\":\"{code}\",\"message\":\"{message}\"}}"
            : $"{{\"code\":\"{code}\",\"message\":\"{message}\",{extraJson}}}";
        return $"{{\"error\":{error}}}";
    }

    private static void SetConnection(object activity)
    {
        var property = activity.GetType().GetProperty(nameof(Microsoft365Activity<string>.Connection));
        property?.SetValue(activity, Reference());
    }
}
