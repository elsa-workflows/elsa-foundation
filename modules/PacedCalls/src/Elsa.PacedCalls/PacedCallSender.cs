using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.PacedCalls;

/// <summary>Sends one call and records its result.</summary>
internal sealed class PacedCallSender(IServiceScopeFactory scopes, PersistenceScope tenant, PacedCallHandBack handBack, TimeProvider time, ILogger<PacedCallSender> logger)
{
    private const int SettleAttempts = 10;
    private static readonly TimeSpan SettleRetryDelay = TimeSpan.FromSeconds(1);

    /// <param name="askedAt">The time just before this host asked for the call. The store counts from a later moment, so this host is never too late without knowing.</param>
    public async Task SendAsync(PacedCall call, LocalEndpoint endpoint, long askedAt)
    {
        try
        {
            await using var scope = await scopes.CreateAsyncScopeAsync(tenant);
            var store = scope.ServiceProvider.GetRequiredService<IPacedCallStore>();
            if (await GetResultAsync(call, endpoint, scope.ServiceProvider, askedAt) is not { } result)
            {
                await store.RemoveAsync(call);
                return;
            }

            var settled = await SettleAsync(store, call, result, endpoint.Endpoint);
            if (settled is null)
                logger.LogWarning("The result {Result} of attempt {Attempt} came too late for call {CallId}.", result.Kind, call.Attempt, call.Id);
            else if (settled.Status == PacedCallStatus.Done && await handBack.OfferNewAsync(settled))
                await store.RemoveAsync(settled);
        }
        catch (Exception error)
        {
            // The clean-up frees the place of this call, and the hand-back offers a stored result again.
            logger.LogWarning(error, "Call {CallId} to {Endpoint} could not be completed.", call.Id, call.Endpoint);
        }
        finally
        {
            endpoint.Wake();
        }
    }

    /// <summary>Sends the call, unless its workflow has ended: then there is no result.</summary>
    private async Task<CallResult?> GetResultAsync(PacedCall call, LocalEndpoint endpoint, IServiceProvider services, long askedAt)
    {
        IPacedCallHandler handler;
        try
        {
            if (!await handBack.IsWantedAsync(call, CancellationToken.None)) return null;
            handler = (IPacedCallHandler)services.GetRequiredService(endpoint.Handler);
        }
        catch (Exception error)
        {
            // Nothing was sent, so this must not end as unknown.
            logger.LogWarning(error, "Call {CallId} to {Endpoint} could not be sent.", call.Id, call.Endpoint);
            return CallResult.Unavailable($"This host could not send the call. {Describe(error)}");
        }

        using var timeout = new CancellationTokenSource(endpoint.Endpoint.CallTimeout, time);
        try
        {
            // A handler that ignores the token, or blocks its thread, still loses its turn.
            return await Task.Run(FindOrSendAsync).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return CallResult.Unknown($"No answer within {endpoint.Endpoint.CallTimeout}.");
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Attempt {Attempt} of call {CallId} to {Endpoint} failed.", call.Attempt, call.Id, call.Endpoint);
            return CallResult.Unknown(Describe(error));
        }

        async Task<CallResult> FindOrSendAsync()
        {
            var latest = PacedCall.LatestSend;
            if (call.MayHaveArrived && handler is IPacedCallLookup lookup && !IsLate())
            {
                if (await lookup.FindAsync(call, timeout.Token) is { } found) return found;
                // The time for this attempt began in time and covers both steps.
                latest = endpoint.Endpoint.CallTimeout;
            }
            // The check is the last thing before the call leaves: this host may have stood still since it got the call.
            return IsLate() ? CallResult.Unavailable("The host was too slow to send the call in time.") : await handler.SendAsync(call, timeout.Token);

            bool IsLate() => time.GetElapsedTime(askedAt) > latest;
        }
    }

    private static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";

    // A result that isn't recorded makes the call unknown, so the store gets some time to come back.
    private async Task<PacedCall?> SettleAsync(IPacedCallStore store, PacedCall call, CallResult result, PacedEndpoint endpoint)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await store.SettleAsync(call, result, endpoint);
            }
            catch (Exception error) when (attempt < SettleAttempts)
            {
                logger.LogWarning(error, "The result of call {CallId} can't be stored yet.", call.Id);
                await Task.Delay(SettleRetryDelay, time);
            }
        }
    }
}
