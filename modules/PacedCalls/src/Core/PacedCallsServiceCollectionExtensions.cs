using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.PacedCalls.Core;

public static class PacedCallsServiceCollectionExtensions
{
    private static readonly TimeSpan LongestTime = TimeSpan.FromDays(365);

    /// <summary>Adds the default rules. Register your own <see cref="IPacingRule"/> or <see cref="IRetryRule"/> first to replace one.</summary>
    public static IServiceCollection AddPacedCallRules(this IServiceCollection services)
    {
        services.TryAddSingleton<IPacingRule, GradualPacingRule>();
        services.TryAddSingleton<IRetryRule, BackoffRetryRule>();
        return services;
    }

    /// <summary>Adds an endpoint whose calls <typeparamref name="THandler"/> sends. Every host needs the same settings for it.</summary>
    /// <exception cref="ArgumentException">A setting can't work, or the endpoint was added before.</exception>
    public static IServiceCollection AddPacedEndpoint<THandler>(this IServiceCollection services, PacedEndpoint endpoint)
        where THandler : class, IPacedCallHandler
    {
        Check(endpoint);
        if (services.Any(service => service.ImplementationInstance is PacedEndpointRegistration other && other.Endpoint.Name == endpoint.Name))
            throw new ArgumentException($"The endpoint '{endpoint.Name}' is added twice.", nameof(endpoint));
        services.TryAddScoped<THandler>();
        return services.AddSingleton(new PacedEndpointRegistration(endpoint with
        {
            CanLookUpCalls = typeof(IPacedCallLookup).IsAssignableFrom(typeof(THandler)),
            HasHealthCheck = typeof(IPacedHealthCheck).IsAssignableFrom(typeof(THandler))
        }, typeof(THandler)));
    }

    private static void Check(PacedEndpoint endpoint)
    {
        // The name is part of a URL in the API.
        Require(endpoint.Name.Length is >= 1 and <= PacedEndpoint.MaxNameLength && char.IsAsciiLetterOrDigit(endpoint.Name[0])
            && endpoint.Name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'),
            nameof(endpoint.Name), $"has 1 to {PacedEndpoint.MaxNameLength} letters, digits, '-', '_' or '.', and starts with a letter or digit");
        Require(endpoint.MaxParallelCalls >= 1, nameof(endpoint.MaxParallelCalls), "is at least 1");
        Require(endpoint.MaxAttempts >= 1, nameof(endpoint.MaxAttempts), "is at least 1");
        Require(endpoint.FailuresBeforeClosing >= 1, nameof(endpoint.FailuresBeforeClosing), "is at least 1");
        Require(endpoint.MinInterval >= TimeSpan.Zero && endpoint.MinInterval <= LongestTime, nameof(endpoint.MinInterval), "is zero to a year");
        Require(endpoint.CallTimeout > TimeSpan.Zero && endpoint.CallTimeout <= TimeSpan.FromDays(1), nameof(endpoint.CallTimeout), "is more than zero and at most a day");
        RequireTime(endpoint.MaxAge, nameof(endpoint.MaxAge));
        RequireBackoff(endpoint.RetryDelay, nameof(endpoint.RetryDelay));
        RequireBackoff(endpoint.TestDelay, nameof(endpoint.TestDelay));

        void RequireBackoff(Backoff backoff, string setting)
        {
            RequireTime(backoff.Initial, $"{setting}.{nameof(backoff.Initial)}");
            RequireTime(backoff.Maximum, $"{setting}.{nameof(backoff.Maximum)}");
            Require(double.IsFinite(backoff.Factor) && backoff.Factor >= 1, $"{setting}.{nameof(backoff.Factor)}", "is at least 1");
        }

        void RequireTime(TimeSpan time, string setting) =>
            Require(time > TimeSpan.Zero && time <= LongestTime, setting, "is more than zero and at most a year");

        void Require(bool isValid, string setting, string rule)
        {
            if (!isValid) throw new ArgumentException($"{setting} of endpoint '{endpoint.Name}' {rule}.", nameof(endpoint));
        }
    }
}
