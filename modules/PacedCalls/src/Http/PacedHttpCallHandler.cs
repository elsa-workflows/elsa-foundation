using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.PacedCalls.Http;

/// <summary>Sends the calls of the HTTP endpoints.</summary>
internal class PacedHttpCallHandler(IHttpClientFactory clients, IEnumerable<PacedHttpEndpoint> endpoints, IPersistenceAccessContextAccessor access,
    IWorkflowHttpConnectionApplier? connections = null, IRuntimeSecretMask? secrets = null) : IPacedCallHandler
{
    private const int LargestAnswer = 256 * 1024;

    public async Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken)
    {
        var endpoint = Find(call.Endpoint);
        using var message = new HttpRequestMessage();
        if (Fill(message, call.Request, endpoint.Settings.BaseAddress) is { } mistake) return CallResult.Invalid(mistake);
        message.Headers.Add(endpoint.Settings.IdHeader, call.Id);
        return await SendAsync(message, endpoint, endpoint.Settings.Interpret, cancellationToken);
    }

    protected PacedHttpEndpoint Find(string name) => endpoints.Single(endpoint => endpoint.Name == name);

    // An exception from here counts as unknown, so only what happens before the message leaves may say that nothing arrived.
    protected async Task<CallResult> SendAsync(HttpRequestMessage message, PacedHttpEndpoint endpoint, Func<PacedHttpAnswer, CallResult> interpret,
        CancellationToken cancellationToken)
    {
        // Each attempt has a mask of its own, because the mask lives as long as the service scope.
        const string attempt = "paced-call";
        try
        {
            if (endpoint.Settings.Connection is { } connection && await AddCredentialsAsync(message, connection, attempt, endpoint.ConnectTimeout, cancellationToken) is { } problem)
                return CallResult.Unavailable(problem);

            using var client = clients.CreateClient(endpoint.ClientName);
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var body = await ReadAsync(response.Content, cancellationToken);
            return interpret(new(response.StatusCode, body is null ? null : secrets?.Mask(attempt, body) ?? body));
        }
        catch (HttpRequestException error) when (error.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError)
        {
            return CallResult.Unavailable($"No connection to the endpoint. {error.Message}");
        }
        catch (OperationCanceledException error) when (error.InnerException is TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            return CallResult.Unavailable($"No connection to the endpoint within {endpoint.ConnectTimeout}.");
        }
        finally
        {
            secrets?.Release(attempt);
        }
    }

    /// <summary>Returns what is wrong with the request, if anything.</summary>
    private static string? Fill(HttpRequestMessage message, string json, Uri baseAddress)
    {
        try
        {
            if (JsonSerializer.Deserialize<PacedHttpRequest>(json, JsonBaseline.Options) is not { } request) return "The request is empty.";
            if (Combine(baseAddress, request.Path) is not { } address) return $"The path '{request.Path}' doesn't stay below the address of the endpoint.";
            message.Method = new HttpMethod(request.Method);
            message.RequestUri = address;
            if (request.Body is not { } body) return null;
            var text = body.ValueKind == JsonValueKind.String ? body.GetString()! : body.GetRawText();
            message.Content = new StringContent(text, new MediaTypeHeaderValue(request.ContentType, Encoding.UTF8.WebName));
            return null;
        }
        catch (Exception error) when (error is JsonException or FormatException or ArgumentException)
        {
            return $"The request is not valid. {error.Message}";
        }
    }

    /// <summary>The address below the base address, or <c>null</c> when the path leads elsewhere.</summary>
    internal static Uri? Combine(Uri baseAddress, string path) =>
        Uri.TryCreate(baseAddress, path, out var address) && baseAddress.IsBaseOf(address) ? address : null;

    /// <summary>Returns why there are no credentials, if there are none.</summary>
    private async Task<string?> AddCredentialsAsync(HttpRequestMessage message, string connection, string attempt, TimeSpan longest, CancellationToken cancellationToken)
    {
        if (connections is null || secrets is null) return $"The connection '{connection}' needs the HttpConnections feature on this host.";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(longest);
        try
        {
            await connections.ApplyAsync(message, connection, access.Current.RequireScope().Value, secrets, attempt, limit.Token);
            return null;
        }
        catch (Exception error)
        {
            // Without the message, which can hold a part of a secret.
            return $"The connection '{connection}' could not be used ({error.GetType().Name}).";
        }
    }

    private static async Task<string?> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            await content.LoadIntoBufferAsync(LargestAnswer, cancellationToken);
            return await content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded }
            or InvalidOperationException { InnerException: ArgumentException })
        {
            // Too large, or in an encoding that this host doesn't know.
            return null;
        }
    }
}

/// <summary>Also tests a closed endpoint, for settings with a health check path.</summary>
internal sealed class CheckedPacedHttpCallHandler(IHttpClientFactory clients, IEnumerable<PacedHttpEndpoint> endpoints, IPersistenceAccessContextAccessor access,
    IWorkflowHttpConnectionApplier? connections = null, IRuntimeSecretMask? secrets = null)
    : PacedHttpCallHandler(clients, endpoints, access, connections, secrets), IPacedHealthCheck
{
    public async Task<bool> IsUpAsync(PacedEndpoint endpoint, CancellationToken cancellationToken)
    {
        var http = Find(endpoint.Name);
        using var message = new HttpRequestMessage(HttpMethod.Get, Combine(http.Settings.BaseAddress, http.Settings.HealthCheckPath!));
        return (await SendAsync(message, http, answer => answer.ToResult(), cancellationToken)).Kind == CallResultKind.Accepted;
    }
}
