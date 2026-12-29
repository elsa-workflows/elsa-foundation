using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Activities;

namespace ApiActivities;

/// <summary>
/// Serves all activities of <see cref="ShopOperations"/>. When the API answers 202 Accepted, the work isn't done yet. The
/// activity then waits and asks again at the address in the answer.
/// </summary>
internal sealed class CallOperation(Operation operation, ActivityInputs inputs, HttpClient http) : StatefulActivity<JsonElement, Uri, object>
{
    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, object? start)
    {
        var body = operation.Inputs.ToDictionary(input => input.Name, input => inputs.Values[input.Name]);
        using var request = new HttpRequestMessage(HttpMethod.Post, operation.Path) { Content = JsonContent.Create(body) };
        return await SendAsync(request, context.CancellationToken);
    }

    // After a wait, also in another process, the activity gets the same inputs and the state that it kept.
    protected override async ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, Uri state, object? payload)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, state);
        return await SendAsync(request, context.CancellationToken);
    }

    private async Task<ActivityTransition> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (operation.NeedsApiKey)
            request.Headers.Add("X-Api-Key", inputs.Get<string>(ShopOperations.ApiKey));
        using var response = await http.SendAsync(request, cancellationToken);
        if (response is { StatusCode: HttpStatusCode.Accepted, Headers.Location: { } location })
        {
            // The next request can carry the API key, so it only goes to the shop itself.
            var status = new Uri(http.BaseAddress!, location);
            return http.BaseAddress!.IsBaseOf(status)
                ? Suspend(status, Wait.For(TimeSpan.FromSeconds(1)))
                : Fault("shop.refused", $"The shop sent {operation.Activity} to another address: {status.Host}.");
        }
        return response.IsSuccessStatusCode
            ? Complete(await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken))
            : Fault("shop.refused", $"The shop answered {(int)response.StatusCode} to {operation.Activity}.");
    }
}
