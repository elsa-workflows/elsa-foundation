using System.Net;
using Elsa.Activities.Http.Sending;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Http.Tests;

/// <summary>Builds the production named client and invokes the HTTP activity with explicit inputs.</summary>
internal static class SendHttpRequestTestSupport
{
    /// <summary>
    /// The category the connectors' named client's logger writes under (the default client handler's category), written out so a
    /// change to the production constant turns the tests red.
    /// </summary>
    public const string ClientLoggerCategory = "System.Net.Http.HttpClient.Elsa.Activities.Http.ClientHandler";

    /// <summary>
    /// A header value built at run time from a Guid (a scheme, a space and a plain word), so no credential-shaped literal
    /// sits in source and every call is distinct.
    /// </summary>
    public static string NewHeaderValue(string scheme = "Bearer") => $"{scheme} canary-{Guid.NewGuid():N}";

    public static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    public static ServiceProvider NewServices(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ActivitiesHttpFeature().ConfigureServices(services);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public static Action<IServiceCollection> StubTransport(Func<HttpRequestMessage, HttpResponseMessage> responder,
        string client = SendHttpRequest.ClientName) =>
        services => services.AddHttpClient(client)
            .ConfigurePrimaryHttpMessageHandler(() => new StubHttpMessageHandler(responder));

    /// <summary>Runs one attempt of the activity with the given inputs, as the host's job does.</summary>
    public static async Task<ActivityTransition> SendAsync(IServiceProvider services,
        Uri? url = null, int[]? expectedStatusCodes = null, ConnectionReference? connection = null,
        IDictionary<string, string[]>? requestHeaders = null, string? content = null, string? contentType = null,
        TimeSpan? timeout = null, bool failWhenRequestFails = false)
    {
        using var scope = services.CreateScope();
        var activity = ActivatorUtilities.CreateInstance<SendHttpRequest>(scope.ServiceProvider);
        activity.Url = url ?? new Uri("https://example.test/resource");
        activity.ExpectedStatusCodes = expectedStatusCodes;
        activity.Connection = connection;
        activity.RequestHeaders = requestHeaders;
        activity.Content = content;
        activity.ContentType = contentType;
        activity.Timeout = timeout;
        activity.FailWhenRequestFails = failWhenRequestFails;
        return await ((IActivity)activity).ExecuteAsync(new("run-http", "send-http", "-", 0, "effect-http"));
    }

    /// <summary>Sends one request with an <c>Authorization</c> value through the client connector activities use.</summary>
    public static async Task<HttpResponseMessage> SendAuthorizedAsync(IServiceProvider services, Uri url, string authorization)
    {
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(HttpActivityConstants.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return await client.SendAsync(request);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
