using System.Diagnostics;
using CShells.Lifecycle;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Hosting;

/// <summary>
/// Starts the hosted services that <see cref="HostPreparationExtensions.AddHostPreparation"/> took over, when a shell
/// activates rather than when the host starts. The generic host ends the process when a hosted service can't start, so a
/// database that is away for a moment would put the host in a restart loop. A failed shell activation leaves the host
/// running and not ready, says why on <c>/health/ready</c>, and is tried again.
/// </summary>
/// <remarks>
/// The services start one after the other, in registration order. One that has started stays started, and the first that
/// fails ends the attempt; the next activation, of any shell, goes on from there. So each must be safe to start again
/// after a failure. Once started, a service hears of the host's start and stop as any hosted service does. A
/// <see cref="BackgroundService"/> whose work fails later is logged and doesn't end the host.
/// </remarks>
internal sealed class HostPreparation(
    [FromKeyedServices(HostPreparation.ServiceKey)] IEnumerable<IHostedService> services,
    ILogger<HostPreparation> logger) : IHostedLifecycleService, IDisposable
{
    /// <summary>The key under which the host's container holds the services that this one starts.</summary>
    public const string ServiceKey = "Elsa.Foundation.Hosting.HostPreparation";

    private readonly Step[] _steps = [.. services.Select(service => new Step(service))];
    private readonly SemaphoreSlim _attempts = new(1, 1);
    private readonly Lock _gate = new();
    private bool _hostStarted;

    /// <summary>Starts what has not started yet, or throws what kept it from starting.</summary>
    public async Task EnsurePreparedAsync(CancellationToken cancellationToken)
    {
        await _attempts.WaitAsync(cancellationToken);
        try
        {
            foreach (var step in _steps)
            {
                if (!step.Started)
                    await StartAsync(step, cancellationToken);
                await NotifyHostStartedAsync(step, cancellationToken);
            }
        }
        finally
        {
            _attempts.Release();
        }
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
            _hostStarted = true;
        foreach (var step in _steps)
            await NotifyHostStartedAsync(step, cancellationToken);
    }

    public Task StoppingAsync(CancellationToken cancellationToken) =>
        ForEachStartedInReverseAsync(service => (service as IHostedLifecycleService)?.StoppingAsync(cancellationToken));

    public Task StopAsync(CancellationToken cancellationToken) =>
        ForEachStartedInReverseAsync(service => service.StopAsync(cancellationToken));

    public Task StoppedAsync(CancellationToken cancellationToken) =>
        ForEachStartedInReverseAsync(service => (service as IHostedLifecycleService)?.StoppedAsync(cancellationToken));

    public void Dispose() => _attempts.Dispose();

    private async Task StartAsync(Step step, CancellationToken cancellationToken)
    {
        var began = Stopwatch.GetTimestamp();
        try
        {
            // Only the start itself listens to the activation: a BackgroundService keeps a link to the token it is given, and
            // the token of an activation can be that of a request.
            using var start = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (step.Service is IHostedLifecycleService lifecycle)
                await lifecycle.StartingAsync(start.Token);
            await step.Service.StartAsync(start.Token);
        }
        catch (Exception exception)
        {
            // The activation that asked for it reports the exception itself.
            logger.LogWarning("Host preparation {Step} failed after {DurationMs} ms: {Error}. The next shell activation tries it again.",
                step.Name, ElapsedMs(began), exception.GetType().Name);
            throw;
        }

        lock (_gate)
            step.Started = true;
        logger.LogInformation("Host preparation {Step} completed in {DurationMs} ms.", step.Name, ElapsedMs(began));
        if (step.Service is BackgroundService { ExecuteTask: { } execution })
            _ = ReportFaultAsync(step, execution);
    }

    private async Task ReportFaultAsync(Step step, Task execution)
    {
        try
        {
            await execution;
        }
        catch (OperationCanceledException)
        {
            // Stopped with the host.
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "{Step} stopped working. Restart the host to start it again.", step.Name);
        }
    }

    /// <summary>Tells a service once that the host has started, whichever of the two starts last.</summary>
    private async Task NotifyHostStartedAsync(Step step, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_hostStarted || !step.Started || step.KnowsHostStarted)
                return;
            step.KnowsHostStarted = true;
        }

        try
        {
            if (step.Service is IHostedLifecycleService lifecycle)
                await lifecycle.StartedAsync(cancellationToken);
        }
        catch
        {
            lock (_gate)
                step.KnowsHostStarted = false;
            throw;
        }
    }

    /// <summary>One service that fails to stop doesn't keep the others from stopping, as in the generic host.</summary>
    private async Task ForEachStartedInReverseAsync(Func<IHostedService, Task?> action)
    {
        Step[] started;
        lock (_gate)
            started = [.. _steps.Where(step => step.Started)];
        List<Exception> errors = [];
        foreach (var step in started.Reverse())
        {
            try
            {
                if (action(step.Service) is { } task)
                    await task;
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        if (errors.Count > 0)
            throw new AggregateException("The host's prepared services did not all stop.", errors);
    }

    private static long ElapsedMs(long began) => (long)Stopwatch.GetElapsedTime(began).TotalMilliseconds;

    private sealed class Step(IHostedService service)
    {
        public IHostedService Service { get; } = service;
        public string Name { get; } = DisplayName(service.GetType());
        public bool Started { get; set; }
        public bool KnowsHostStarted { get; set; }

        // A migrator is generic over its module's context, and only that says which module it is.
        private static string DisplayName(Type type) => type.IsGenericType
            ? $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(argument => argument.Name))}>"
            : type.Name;
    }
}

/// <summary>
/// Prepares the host as the first work of every shell activation, right after the options checks of the shell and before
/// anything of the shell itself uses the database.
/// </summary>
internal sealed class HostPreparationInitializer(HostPreparation preparation) : IShellInitializer
{
    public const int PrepareOrder = -900;

    public Task InitializeAsync(CancellationToken cancellationToken = default) => preparation.EnsurePreparedAsync(cancellationToken);
}

public static class HostPreparationExtensions
{
    /// <summary>
    /// Makes the hosted services that <paramref name="add"/> registers start with the first shell activation instead of with
    /// the host. Use it for what shells need from the host's own database, such as cluster membership or the key ring: when
    /// that database is away or its schema is behind, the host stays up, is not ready, and tries again.
    /// </summary>
    /// <remarks>
    /// It takes <see cref="FoundationShellHostingExtensions.AddFoundationShellHosting"/> to start them. Each service must be
    /// safe to start again after its start failed. Prepare a key ring in a database after <c>AddAuthentication</c> and every
    /// other call that adds Data Protection: each registers a loader that would read the database as the host starts.
    /// </remarks>
    public static IServiceCollection AddHostPreparation(this IServiceCollection services, Action<IServiceCollection> add)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(add);
        var before = services.ToHashSet();
        add(services);
        foreach (var hosted in services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && !before.Contains(descriptor)).ToArray())
        {
            services.Remove(hosted);
            services.Add(new ServiceDescriptor(typeof(IHostedService), HostPreparation.ServiceKey, (provider, _) => Create(hosted, provider), ServiceLifetime.Singleton));
        }

        return services;
    }

    private static object Create(ServiceDescriptor hosted, IServiceProvider provider) =>
        hosted.ImplementationInstance ??
        hosted.ImplementationFactory?.Invoke(provider) ??
        ActivatorUtilities.CreateInstance(provider, hosted.ImplementationType!);
}
