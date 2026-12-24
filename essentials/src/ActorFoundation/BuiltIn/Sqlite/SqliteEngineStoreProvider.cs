using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Microsoft.Extensions.Logging;

namespace Kernel.Foundation.Sqlite;

/// <summary>Keeps the engine's state in a dedicated SQLite file that one host uses at a time.</summary>
/// <param name="path">The database file. Its directory must exist.</param>
/// <param name="migrate">Applies or checks the engine's migrations on a connection string.</param>
public sealed class SqliteEngineStoreProvider(string path, Func<string, CancellationToken, Task> migrate) : IEngineStoreProvider
{
    /// <summary>The name that selects SQLite.</summary>
    public const string ProviderName = "SQLite";

    public string Name => ProviderName;

    public IEngineStore Create(EngineStoreHost host) => new Store(Path.GetFullPath(path), migrate, host);

    private sealed class Store(string path, Func<string, CancellationToken, Task> migrate, EngineStoreHost host) : IEngineStore
    {
        private SqliteEmbeddedFoundation? _foundation;

        private SqliteEmbeddedFoundation Foundation => _foundation ??
            throw new InvalidOperationException("Install the SQLite kernel store before opening it.");

        public bool TakesSeveralHosts => false;

        public Task PrepareAsync(CancellationToken token) =>
            SqliteEmbeddedHosting.PrepareStoreAsync(path, host.ActorType, protectsStarts: true, host.PublisherScope, migrate, token);

        public Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token)
        {
            _foundation ??= host.WorkerScope is not null
                ? SqliteEmbeddedFoundation.ForHostedPickup(path, host.Node, host.ActorType, host.ScheduleActorType, protectRootStart, host.PublisherScope)
                : SqliteEmbeddedFoundation.WithRootStartProtection(path, host.Node, host.ActorType, protectRootStart, host.PublisherScope);
            return Foundation.PrepareStoreAsync(migrate, token);
        }

        public ValueTask<long> ReadClockAsync(CancellationToken token) => Foundation.ReadClockAsync(token);

        public async ValueTask<EngineStoreAccess> OpenAsync(CancellationToken token) =>
            new(await Foundation.OpenIngressAsync(token), Foundation.CreateReads(), Foundation, Foundation.AdmitRetentionDeleteAsync)
            { AssignmentBackedJobAdmission = Foundation.AssignmentPickupSelected };

        public Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token) =>
            Foundation.OpenIngressWithOperatorsAsync(authorize, token);

        public IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Foundation.BindProtectedRootStarts(scope);

        public IPreparedRootStartHandoff BindPreparedStarts(BoundScope scope) => Foundation.BindPreparedRootStartQualification(scope);

        public Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance, CancellationToken token) =>
            Foundation.ConfirmPreparedStartAsync(scope, actor, issuance, token);

        public Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token) => Foundation.PrunePreparedStartsAsync(scope, token);

        public ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
            CancellationToken token) => Foundation.ConfirmChildBirthAsync(scope, actor, issuance, token);

        public IEventStartAdmissions BindEventStarts(BoundScope scope) => Foundation.BindEventStarts(scope);

        public IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) => Foundation.BindAuthoredStandaloneEvents(scope);

        public IScheduleRootControls BindScheduleControls() => Foundation.BindScheduleControls(host.ScheduleActorType);

        public ValueTask<IScheduleOccurrenceAdmissions> OpenScheduleOccurrencesAsync(BoundScope scope, CancellationToken token) =>
            ValueTask.FromResult(Foundation.BindScheduleOccurrences(scope, host.ScheduleActorType));

        public IEngineOwner CreateOwner(EngineOwnerSettings settings)
        {
            var logger = settings.Logs.CreateLogger<SqliteEmbeddedHostedService>();
            if (host.WorkerScope is { } scope && settings.LocalWorker is { } worker)
                return Foundation.CreatePickupOwner(scope, settings.Actor, settings.Schedule, worker,
                    settings.ProtectChildBirths, settings.InlineStarts, settings.EndProcess, settings.RetentionWindow, logger);
            if (host.WorkerScope is not null || settings.LocalWorker is not null)
                throw new InvalidOperationException("The SQLite store and its worker must be configured together.");
            return Foundation.CreateInlineQualification(settings.Actor, settings.Schedule, settings.ProtectChildBirths,
                settings.InlineStarts, settings.EndProcess, settings.RetentionWindow, logger);
        }
    }
}
