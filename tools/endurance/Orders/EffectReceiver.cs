using Elsa.Endurance.Checks;
using Elsa.Endurance.Scenarios;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Elsa.Endurance.Orders;

/// <summary>
/// The outside world of the workflows: every step calls it over HTTP. Like a real payment service it recognises the
/// <c>Idempotency-Key</c>, and gives a repeated request the answer that the first one got.
/// </summary>
internal sealed class EffectReceiver : IAsyncDisposable
{
    private static readonly TimeSpan LongestAnswer = TimeSpan.FromSeconds(2);

    private readonly WebApplication _app;

    private EffectReceiver(WebApplication app) => _app = app;

    public Uri Address { get; private set; } = null!;

    public static async Task<EffectReceiver> StartAsync(OrderBook orders, IReadOnlyCollection<Scenario> scenarios, Findings findings)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var receiver = new EffectReceiver(builder.Build());
        receiver._app.MapPost("/effects/{order}/{step}", async (string order, string step, HttpRequest request) =>
        {
            var key = request.Headers["Idempotency-Key"].ToString();
            using var body = new StreamReader(request.Body);
            var content = await body.ReadToEndAsync();
            if (orders.Find(order, key, scenarios) is not { } known)
            {
                findings.Add("late effect", order, $"Step '{step}' came after the order was checked and closed (key {key}).");
                return Results.StatusCode(StatusCodes.Status410Gone);
            }

            var effect = known.Receive(step, key, content);

            // The effect has happened, but Elsa doesn't know it yet. A host that dies now makes another one ask again.
            await Task.Delay(Random.Shared.NextDouble() * LongestAnswer);
            return Results.Text(effect.Receipt, statusCode: effect.Accepted ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });
        await receiver._app.StartAsync();
        receiver.Address = new Uri(receiver._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        return receiver;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
