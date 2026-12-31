using Elsa.PacedCalls.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.PacedCalls.Http;

public static class PacedHttpServiceCollectionExtensions
{
    private static readonly TimeSpan LongestConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Adds an endpoint that is called over HTTP. A workflow gives the <c>method</c>, <c>path</c>, <c>body</c> and
    /// <c>contentType</c> as the request of its call; only the path is required. Every host needs the same settings.
    /// </summary>
    /// <returns>The endpoint's own HTTP client, for a client certificate or a proxy. Change its handler with <c>UseSocketsHttpHandler</c>
    /// and don't replace it: the one here follows no redirects and knows when a connection failed to open.</returns>
    /// <exception cref="ArgumentException">A setting can't work, or the endpoint was added before.</exception>
    public static IHttpClientBuilder AddPacedHttpEndpoint(this IServiceCollection services, PacedEndpoint endpoint, PacedHttpSettings settings)
    {
        Check(endpoint.Name, settings);
        if (settings.HealthCheckPath is null) services.AddPacedEndpoint<PacedHttpCallHandler>(endpoint);
        else services.AddPacedEndpoint<CheckedPacedHttpCallHandler>(endpoint);

        var connectTimeout = endpoint.CallTimeout / 3 < LongestConnectTimeout ? endpoint.CallTimeout / 3 : LongestConnectTimeout;
        var http = new PacedHttpEndpoint(endpoint.Name, settings, connectTimeout);
        services.AddSingleton(http);
        return services.AddHttpClient(http.ClientName)
            .UseSocketsHttpHandler((handler, _) =>
            {
                handler.AllowAutoRedirect = false;
                handler.UseCookies = false;
                handler.ConnectTimeout = connectTimeout;
                // A call that leaves just when the server closes an idle connection ends as unknown, so close it first.
                handler.PooledConnectionIdleTimeout = IdleTimeout;
            })
            // Hosts often give every client a handler that retries, and that could make the endpoint act twice.
            .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
            // The module's own timeout ends a call. The default logs would show the paths that workflows send.
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers();
    }

    private static void Check(string endpoint, PacedHttpSettings settings)
    {
        var address = settings.BaseAddress;
        Require(address.IsAbsoluteUri && address.Scheme is "https" or "http" && address.UserInfo == "" && address.Query == "" && address.Fragment == "" &&
            address.AbsolutePath.EndsWith('/'), nameof(settings.BaseAddress), "is an http or https address that ends with a slash, without credentials or a query");
        Require(CanAddHeader(settings.IdHeader), nameof(settings.IdHeader), "is the name of a request header");
        Require(settings.HealthCheckPath is null || PacedHttpCallHandler.Combine(address, settings.HealthCheckPath) is not null,
            nameof(settings.HealthCheckPath), $"stays below {nameof(settings.BaseAddress)}");

        void Require(bool isValid, string setting, string rule)
        {
            if (!isValid) throw new ArgumentException($"{setting} of endpoint '{endpoint}' {rule}.", nameof(settings));
        }
    }

    private static bool CanAddHeader(string name)
    {
        using var message = new HttpRequestMessage();
        return message.Headers.TryAddWithoutValidation(name, "id");
    }
}
