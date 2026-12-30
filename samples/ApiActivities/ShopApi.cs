using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ApiActivities;

/// <summary>Stands in for the shop's API, so the sample runs without a server. To call a real one, use
/// a handler with <c>AllowAutoRedirect = false</c>, or a redirect can take the API key to another server.</summary>
public sealed class ShopApi : HttpMessageHandler
{
    public const string ApiKey = "s3cret-shop-key";

    private readonly TaskCompletionSource<string> _confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether the carrier has accepted the shipment. Until then the shop answers that it is still busy.</summary>
    public bool CarrierHasAccepted { get; set; }

    /// <summary>The last request of the workflow: the confirmation of the order.</summary>
    public Task<string> Confirmed => _confirmed.Task;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/shipments", StringComparison.Ordinal) && !HasApiKey(request))
            return new(HttpStatusCode.Unauthorized);
        switch (path)
        {
            case "/products/price":
                return Answer(12.50m);
            case "/orders":
                return Answer("ORDER-1");
            case "/shipments":
            case "/shipments/1" when !CarrierHasAccepted:
                return new(HttpStatusCode.Accepted) { Headers = { Location = new Uri("/shipments/1", UriKind.Relative) } };
            case "/shipments/1":
                return Answer("TRACK-1");
            case "/orders/confirm":
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                _confirmed.TrySetResult($"{body.GetProperty("Order")} is on its way with {body.GetProperty("TrackingCode")}");
                return Answer(true);
            default:
                return new(HttpStatusCode.NotFound);
        }
    }

    private static bool HasApiKey(HttpRequestMessage request) =>
        request.Headers.TryGetValues("X-Api-Key", out var keys) && keys.Contains(ApiKey);

    private static HttpResponseMessage Answer<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}
