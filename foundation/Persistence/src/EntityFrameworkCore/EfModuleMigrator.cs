using System.Diagnostics;
using CShells.Lifecycle;
using CShells.Features;
using Elsa.Persistence.EntityFrameworkCore.SchemaBackfill;
using Elsa.Persistence.EntityFrameworkCore.SchemaFinalization;
using Elsa.Persistence.Schema.SchemaFinalization;
using Elsa.Persistence.EntityFrameworkCore.HostMigration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Applies or validates one module context's migrations on both lifecycle hooks: CShells activates and
/// reloads shells through <see cref="IShellInitializer"/>, while plain hosts start <see cref="IHostedService"/>s.
/// The host-wide <see cref="EfMigrateOptions"/> choose between auto-migrate and fail-closed validate, bound from
/// <see cref="EfMigrateOptions.SectionName"/>, so an operator can apply migrations out of process and start hosts
/// in validate mode without a code change.
/// </summary>
/// <remarks>
/// A pending contracting migration whose schema family is not yet finalized at the version its opt-out names refuses
/// the whole pending batch here, under both policies, before any of it runs: that check is
/// <see cref="EfDatabaseMigrator"/>'s, so the persistence tool's <c>apply</c> makes it too. On a database no host has
/// admitted the module in, the migrator creates each contracted family's record first, naming this host's member.
/// Once the schema is current and its post-migration actions audited, the module's finalization gate admits it:
/// a family whose finalized version this host cannot read refuses the module here, under both
/// policies, before any shell task, seeder or store touches its tables, exactly as a pending migration under
/// <see cref="EfMigratePolicy.Validate"/> does. The gate then keeps evaluating and refreshing in the background until
/// the shell or host stops, so writers switch versions without a restart or a shell reload. Beside it runs the
/// module's post-finalization backfill, which upgrades the rows below each family's finalized version and
/// records the family complete. It runs here, in the shell with the shell's services, and not as a post-migration action,
/// whose audit at Prepare would refuse the very module finalization needs active.
/// </remarks>
public sealed class EfModuleMigrator<TContext>(
    IServiceScopeFactory scopes,
    EfModuleMigration<TContext> migration,
    IOptions<EfMigrateOptions> options,
    IServiceProvider services) : IHostedService, IShellInitializer, IElsaStoreMigration, IAsyncDisposable, IDisposable
    where TContext : DbContext
{
    private readonly SemaphoreSlim _admission = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private int _disposed;
    private EfSchemaModuleGate? _gate;
    private Task? _gateLoop;
    private Task? _backfillLoop;

    /// <summary>The module's finalization gate, once it has admitted the module.</summary>
    public EfSchemaModuleGate? Gate => _gate;

    public Task InitializeAsync(CancellationToken cancellationToken = default) => ApplyAsync(cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken) => ApplyAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => StopGateAsync();

    public async ValueTask DisposeAsync()
    {
        // A container may dispose one registration through both interfaces; the second finds nothing left to stop.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await StopGateAsync();
        _stopping.Dispose();
        _admission.Dispose();
    }

    /// <summary>For a container disposed synchronously: the gate's loop ends as soon as it is cancelled.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    bool IElsaStoreMigration.HostOwned => migration.HostComposed;

    /// <summary>Applies the module's migrations and audits its post-migration actions, without admitting the module or starting its loops.</summary>
    async Task IElsaStoreMigration.MigrateAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<TContext>() is { } context)
            await ApplyMigrationsAsync(context, options.Value.WithPolicy(EfMigratePolicy.AutoMigrate), cancellationToken);
    }

    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        // A later backend switch can replace this module's EF registration; nothing is left to migrate then.
        var context = scope.ServiceProvider.GetService<TContext>();
        if (context is null)
            return;
        var logger = services.GetService<ILogger<EfModuleMigrator<TContext>>>();
        var began = Stopwatch.GetTimestamp();
        try
        {
            await ApplyMigrationsAsync(context, options.Value, cancellationToken);
            await AdmitAsync(context, cancellationToken);
        }
        catch (Exception exception)
        {
            // Whoever starts the module reports the exception itself.
            logger?.LogWarning("The database schema of module {Module} isn't ready after {DurationMs} ms ({Policy}): {Error}.",
                migration.Module, ElapsedMs(), options.Value.Policy, exception.GetType().Name);
            throw;
        }
        logger?.LogInformation("The database schema of module {Module} is ready after {DurationMs} ms ({Policy}).",
            migration.Module, ElapsedMs(), options.Value.Policy);

        long ElapsedMs() => (long)Stopwatch.GetElapsedTime(began).TotalMilliseconds;
    }

    private async Task ApplyMigrationsAsync(TContext context, EfMigrateOptions migrate, CancellationToken cancellationToken)
    {
        // Applying waits for other hosts (EfMigrationLock) and is idempotent, so running on both hooks is safe. A record
        // created before a contracting migration names this host's member (#2136).
        await EfDatabaseMigrator.ApplyAsync(
            context,
            migration.ExpectedProviderName,
            migrate,
            services.GetService<IEfSchemaFleet>()?.GetLocalStanding().Member,
            cancellationToken);
        // Under both policies, and only ever after the schema is known to be current: an audit that
        // read a pre-migration schema would answer a question about a database that no longer exists. Under
        // Validate the line above has already thrown for a pending migration, so reaching here means current.
        await EfPostMigrationActions.EnsureNotRequiredAsync(
            context,
            migration.Module,
            migration.Provider,
            migration.PostMigration,
            cancellationToken);
    }

    /// <summary>
    /// Admits the module through its finalization gate, once however many hooks run, and starts the gate's background
    /// evaluation and refresh. A refusal propagates, so the shell or host does not activate the module.
    /// </summary>
    private async Task AdmitAsync(TContext context, CancellationToken cancellationToken)
    {
        await _admission.WaitAsync(cancellationToken);
        try
        {
            // A migrator that has stopped admits nothing: whatever it admitted now would never be deactivated.
            if (_gate is not null || _stopping.IsCancellationRequested)
                return;
            var families = EfSchemaModuleFamilies.For(migration.Module, typeof(TContext).Assembly);
            // A context that owns no schema family, such as a test's own, has nothing to finalize.
            if (families.Chains.Count == 0)
                return;

            var gate = new EfSchemaModuleGate(
                families,
                services.GetService<IEfSchemaFleet>(),
                services.GetService<EfSchemaFinalizationObservations>() ?? new EfSchemaFinalizationObservations(),
                services.GetService<IOptions<EfSchemaFinalizationOptions>>()?.Value ?? new EfSchemaFinalizationOptions(),
                services.GetService<TimeProvider>(),
                services.GetService<ILoggerFactory>()?.CreateLogger<EfModuleMigrator<TContext>>(),
                publishBeforeRead: !migration.HostComposed);
            // Stopping cancels an activation in flight, so a store call that hangs cannot stall the stop or leave the
            // activation reported active without bound: the gate's own catch deactivates it.
            using var activation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping.Token);
            await gate.ActivateAsync(context, activation.Token);
            // CancelAsync sets the stopping flag at once but cancels the linked token from a queued callback, so the
            // activation can finish first (#2221): a stop that began in flight still cancels the admission.
            if (_stopping.IsCancellationRequested)
            {
                gate.Deactivate();
                throw new OperationCanceledException(_stopping.Token);
            }

            // Before the gate is registered, so whatever finds it can have it refresh or read its status on demand.
            gate.UseContexts(WithContextAsync);
            services.GetService<EfSchemaFinalizationGates>()?.Register(typeof(TContext), gate);
            _gate = gate;
            _gateLoop = Task.Run(() => gate.RunAsync(WithContextAsync, _stopping.Token), CancellationToken.None);
            var backfill = new EfSchemaBackfill(
                gate,
                services.GetService<IEfSchemaFleet>(),
                services.GetService<IOptions<EfSchemaBackfillOptions>>()?.Value ?? new EfSchemaBackfillOptions(),
                services.GetService<TimeProvider>(),
                services.GetService<ILoggerFactory>()?.CreateLogger<EfSchemaBackfill>());
            _backfillLoop = Task.Run(() => backfill.RunAsync(WithBackfillScopeAsync, _stopping.Token), CancellationToken.None);
        }
        finally
        {
            _admission.Release();
        }
    }

    private async Task WithContextAsync(Func<DbContext, Task> action, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<TContext>() is { } context)
            await action(context);
    }

    /// <summary>
    /// The backfill's scope: a fresh one of the shell, with the module's context. A shell that cannot resolve the context
    /// fails the backfill's round rather than skipping its work, which the backfill would otherwise read as "nothing found".
    /// </summary>
    private async Task WithBackfillScopeAsync(Func<EfSchemaBackfillScope, Task> action, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await action(new EfSchemaBackfillScope(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<TContext>()));
    }

    /// <summary>
    /// Stops the gate's loops and ends the module's activity in the report. It cancels an admission in flight and waits for
    /// it to end, and a stopped migrator admits nothing after, so a gate that activates as the migrator stops is deactivated
    /// here rather than left active for good. An admission in flight when the stop begins ends cancelled.
    /// </summary>
    private async Task StopGateAsync()
    {
        if (!_stopping.IsCancellationRequested)
            await _stopping.CancelAsync();
        await _admission.WaitAsync();
        try
        {
            // After the loops, so the report keeps saying the module is active while a round of it could still write rows,
            // and whether or not one of them faulted.
            try
            {
                foreach (var loop in new[] { _gateLoop, _backfillLoop }.OfType<Task>())
                {
                    try
                    {
                        await loop;
                    }
                    catch (OperationCanceledException)
                    {
                        // The loop was stopped mid-round; a shell or host that is disposing is not failing.
                    }
                }
            }
            finally
            {
                _gate?.Deactivate();
            }
        }
        finally
        {
            _admission.Release();
        }
    }
}

/// <summary>
/// Stops the shell's <see cref="EfModuleMigrator{TContext}"/> loops during the drain, while the shell's services are still
/// usable. The migrator is the shell's singleton, so this stops the instance the shell initializer started; the disposal that
/// follows finds it stopped.
/// </summary>
internal sealed class StopEfModuleMigratorTerminator<TContext>(EfModuleMigrator<TContext> migrator) : IShellTerminator
    where TContext : DbContext
{
    public Task TerminateAsync(CancellationToken cancellationToken = default) => migrator.StopAsync(cancellationToken);
}

/// <summary>
/// The provider a module context must be bound to before its migrations run, and what its
/// <c>[EfModule]</c> declares for after they have. Resolved once, at registration, so a
/// declaration this build cannot honour is refused while a host is still wiring itself up rather than
/// mid-migrate.
/// </summary>
/// <param name="HostComposed">
/// True for a module composed once on the host container and migrated before cluster membership joins, the membership
/// module itself. Its finalization gate cannot publish this host's report before reading its records, because the join
/// is that publish, so it is admitted without one and admitted again, publish first, once the member has joined.
/// </param>
public sealed record EfModuleMigration<TContext>(
    string ExpectedProviderName,
    string Module,
    string Provider,
    IReadOnlyList<IEfPostMigrationAction> PostMigration,
    bool HostComposed = false) where TContext : DbContext;

public static class EfModuleMigrationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the migrator for <typeparamref name="TContext"/>, the base context a module resolves, whose
    /// provider-derived registration must use <paramref name="provider"/>. Repeat calls keep one migrator.
    /// </summary>
    public static IServiceCollection AddEfModuleMigrations<TContext>(this IServiceCollection services, string provider)
        where TContext : DbContext =>
        services.AddEfModuleMigrations<TContext>(provider, onShellActivation: true);

    /// <summary>
    /// Registers the migrator for <typeparamref name="TContext"/> as a plain-host hosted service only, for a module
    /// composed once on the host container rather than by a shell feature. CShells copies every root registration into
    /// each shell's container, so the shell hook <see cref="AddEfModuleMigrations{TContext}"/> adds would migrate the
    /// module again on every shell activation, resolving its context from the shell's configuration rather than the
    /// host's. Here the host alone applies or validates it, once, before any later hosted service touches its store.
    /// </summary>
    public static IServiceCollection AddEfModuleHostMigrations<TContext>(this IServiceCollection services, string provider)
        where TContext : DbContext =>
        services.AddEfModuleMigrations<TContext>(provider, onShellActivation: false);

    /// <summary>
    /// Binds <see cref="EfMigrateOptions"/> to the container's configuration, for a module that applies its migrations itself.
    /// One binding per container however many modules ask for it; a host that configures the policy in code after this call
    /// still wins, because <c>IConfigureOptions</c> run in registration order.
    /// </summary>
    public static IServiceCollection AddEfMigrateOptions(this IServiceCollection services)
    {
        services.AddOptions<EfMigrateOptions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<EfMigrateOptions>, EfMigrateOptionsConfigurator>());
        return services;
    }

    private static IServiceCollection AddEfModuleMigrations<TContext>(this IServiceCollection services, string provider, bool onShellActivation)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        // The module's own [EfModule], when it has one: a test context or a context registered outside the
        // descriptor declares no post-migration action, so its absence is "nothing to audit", not a fault.
        var descriptor = EfModuleCatalog.Discover([typeof(TContext).Assembly])
            .SingleOrDefault(candidate => candidate.ContextType == typeof(TContext));
        var module = descriptor?.Name ?? typeof(TContext).Name;
        // A schema family whose upcaster chain has a gap, a duplicate, a branch or a cycle, or that does not end at its
        // current version, is refused here, while the host is wiring itself up.
        EfSchemaChain.EnsureSound(typeof(TContext).Assembly, module);
        var migration = new EfModuleMigration<TContext>(
            EfRelationalProviderBinding.ExpectedProviderName(provider),
            module,
            EfRelationalProviderBinding.Select(provider, module, "Sqlite", "SqlServer", "PostgreSql", "MySql"),
            EfPostMigrationActions.Create(module, descriptor?.PostMigration ?? []),
            HostComposed: !onShellActivation);
        // Registered first so the validator that reports a missing engine starts ahead of every migrator.
        services.AddEfProviderBindingValidation<TContext>(provider);
        foreach (var existing in services.Where(descriptor => descriptor.ServiceType == typeof(EfModuleMigration<TContext>)).ToArray())
            services.Remove(existing);
        services.AddSingleton(migration);
        services.AddEfMigrateOptions();
        // One registry of finalization gates per container, and the gate's timings from that container's configuration.
        services.TryAddSingleton<EfSchemaFinalizationGates>();
        services.AddOptions<EfSchemaFinalizationOptions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<EfSchemaFinalizationOptions>, EfSchemaFinalizationOptionsConfigurator>());
        services.AddOptions<EfSchemaBackfillOptions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<EfSchemaBackfillOptions>, EfSchemaBackfillOptionsConfigurator>());
        if (services.Any(descriptor => descriptor.ServiceType == typeof(EfModuleMigrator<TContext>)))
            return services;
        // The shell and plain host share one migrator. CShells preserves its singleton lifetime
        // when the initialization scope ends, so the finalization gate keeps refreshing.
        services.AddSingleton<EfModuleMigrator<TContext>>();
        if (onShellActivation)
        {
            // The schema must exist before shell tasks and seeders run at Start.
            services.AddShellInitializer<EfModuleMigrator<TContext>>(LifecyclePhase.Prepare, 0);
            // A shell has no IHostedService stop, and the container's disposal marks the provider disposed before it reaches
            // the migrator, so a round still running then fails on a dead provider (#2236). The drain stops the loops
            // first, while the shell's services are usable; Start, like the Tasks feature's terminator, is the first
            // teardown phase, ahead of anything that flushes or closes what a round reads.
            services.AddShellTerminator<StopEfModuleMigratorTerminator<TContext>>(LifecyclePhase.Start, 0);
        }
        services.AddSingleton<IElsaStoreMigration>(provider => provider.GetRequiredService<EfModuleMigrator<TContext>>());
        // Plain hosts have no shell lifecycle; there the hosted service is what applies the migrations.
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<EfModuleMigrator<TContext>>());
        return services;
    }
}
