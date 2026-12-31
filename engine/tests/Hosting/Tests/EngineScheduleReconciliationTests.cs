using Elsa.Workflows.Engine.Serving;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Elsa.Workflows.Engine.Testing;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Actor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using ContractAdmission = Elsa.Actors.Core.Admission;
using Native = Elsa.Workflows.Engine.Model;
using StartSpec = Elsa.Actors.Core.StartSpec;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EngineScheduleReconciliationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 11, 0, 0, TimeSpan.Zero);
    private static readonly TriggerScope Unqualified = new(new(PersistenceScope.DefaultValue), null);
    private static readonly TriggerScope Named = Unqualified with { TenantId = PersistenceScope.DefaultValue };
    private static readonly ActorRef Schedule = new(new string('A', 64));
    private static readonly ActorRef Birth = new(new string('B', 64));
    private static readonly string Timer = "~" + new string('C', 64);
    private const string Key = "schedule:definition:trigger";

    [Fact]
    public Task Reconciliation_settles_scoped_control_delivery_and_retirement() => CheckReconciliationAsync(stopDuringMalformedVisit: false);

    [Fact]
    public Task Reconciliation_stops_without_a_worker_error_when_a_malformed_occurrence_is_in_flight() =>
        CheckReconciliationAsync(stopDuringMalformedVisit: true);

    private static async Task CheckReconciliationAsync(bool stopDuringMalformedVisit)
    {
        var executable = ExecutableOf("artifact", "definition", Node("trigger", Types.Timer, [Literal("Interval", "PT1S", "String")]));
        var material = new InMemoryWorkflowExecutableStore();
        await material.SaveAsync(executable);
        var references = new InMemoryWorkflowExecutableSourceReferenceStore();
        var slotId = WorkflowActivationSlotIdentity.Create("definition", "Green");
        var sourceId = WorkflowActivationReferenceIdentity.Create("publication");
        await references.SaveAsync(new(sourceId, "artifact", "definition", "definition", "1", "definition",
            executable.Identity.DefinitionVersionId, "1", Now, Now, WorkflowExecutableReferenceScope.Published,
            ActivationId: "publication", SlotId: slotId, TenantId: Named.TenantId));
        var active = new RuntimeScheduleControl(Named, Key, "definition", "trigger", 4,
            new(slotId, "Green", "publication", 1, sourceId, executable.Identity,
                new(new string('C', 64), EngineScheduleClaim.Stimulus(new("artifact", "trigger", Native.NativeSchedule.Interval, "PT1S")), Now)));
        var stop = active with { Scope = Unqualified, Owner = null, Revision = 3 };
        var foreign = stop with { Scope = new(new("foreign"), "foreign") };
        var pinned = Actor.Start(Native.NativeExecutionModel.Start("artifact", triggerNode: "trigger",
            trigger: System.Text.Json.Nodes.JsonValue.Create(Key), definition: "definition") with
        {
            ExecutableSelection = JsonSerializer.Serialize(executable.Identity)
        });
        var older = Offer(Unqualified, 5);
        var named = Offer(Named, 6);
        var malformed = Offer(Unqualified, 7) with { PinnedStart = "{}" };
        var released = Offer(Unqualified, 8);
        var dependent = Offer(Named, 9);
        var fixture = new Fixture(active, stop, foreign, older, named, malformed, released, dependent);
        var services = new ServiceCollection()
            .AddScoped(_ => new Access())
            .AddScoped<IPersistenceAccessContextAccessor>(sp => sp.GetRequiredService<Access>())
            .AddScoped<IPersistenceAccessContextBinder>(sp => sp.GetRequiredService<Access>())
            .AddScoped(sp => new RuntimeLedger(fixture, sp.GetRequiredService<Access>()))
            .AddScoped<IRuntimeScheduleControlScanStore>(sp => sp.GetRequiredService<RuntimeLedger>())
            .AddScoped<IRuntimeScheduleOccurrenceDeliveryStore>(sp => sp.GetRequiredService<RuntimeLedger>())
            .AddScoped<IRuntimeScheduleOccurrenceRetirementStore>(sp => sp.GetRequiredService<RuntimeLedger>())
            .AddScoped<IRuntimeScheduleOccurrenceStore>(sp => sp.GetRequiredService<RuntimeLedger>())
            .AddSingleton(new WorkflowActivationStrategies([]))
            .AddSingleton<IRuntimePersistenceModeResolver>(new EnginePersistenceModeResolver(PersistenceMode.Balanced))
            .AddSingleton(FixtureActivityRegistry(EngineHostCapabilities.All))
            .AddSingleton<IWorkflowExecutableStore>(material)
            .AddSingleton<IWorkflowExecutableSourceReferenceStore>(references);
        await using var runtime = services.BuildServiceProvider(validateScopes: true);
        var clock = new PulseClock();
        var log = new RecordingLogger();
        var provider = new EngineScheduleProvider(Apply, Admit, Confirm);
        var worker = new EngineScheduleReconciliationWorker(runtime.GetRequiredService<IServiceScopeFactory>(), Named, ContractScopes.Bind("default"),
            EngineHostCapabilities.All, SelectSchedules, provider, _ => ValueTask.FromResult(Now.ToUnixTimeMilliseconds()), clock, log);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var count = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        if (stopDuringMalformedVisit)
        {
            await StopDuringMalformedVisitAsync(worker, log, fixture, count, deadline.Token);
            return;
        }

        var running = worker.RunAsync(count.Token);
        try
        {
            await fixture.InitialPass.Task.WaitAsync(deadline.Token);
            try
            {
                await worker.RunAsync(count.Token);
                throw new Exception("A second loop was allowed for one shell.");
            }
            catch (InvalidOperationException) { }
            Require(fixture.Controls.SequenceEqual([(Unqualified, (string?)null)]), "controls were read once through the normalized scope");
            Require(fixture.Deliveries.Select(read => read.Scope).Distinct().ToHashSet().SetEquals([Unqualified, Named]),
                "both exact default ledger aliases were scanned");
            Require(fixture.Retirements.SetEquals([released]) && fixture.Proofs.SetEquals([released, dependent]),
                "only retirement with irreversible proof and released dependents dropped its pin");
            Require(fixture.Header is { Revision: 4, Authority: { } } header &&
                    await worker.CreateAcceptor().TryAcceptAsync(new("default", Schedule, 10, Timer, Now.ToUnixTimeMilliseconds(),
                        Now.AddMinutes(1).ToUnixTimeMilliseconds(), header.Authority), deadline.Token) &&
                    fixture.Accepted is { Scope: var acceptedScope } && acceptedScope == Named,
                "the composed acceptor uses a fresh shell scope and preserves the exact named publication alias");

            clock.Advance(TimeSpan.FromMinutes(2));
            await fixture.BoundedPageFinished.Task.WaitAsync(deadline.Token);
            clock.Advance(TimeSpan.FromMinutes(2));
            await fixture.RetryPass.Task.WaitAsync(deadline.Token);
            Require(fixture.Admissions.GetValueOrDefault(older.Id) == 2 && fixture.Marks[older.Id] == Birth.Id &&
                    fixture.Marks[named.Id] == Birth.Id && fixture.Admissions.GetValueOrDefault(malformed.Id) == 0,
                "unknown acknowledgement retries the same durable birth, and a malformed pin does not block its page");
            var deliveryPass = fixture.Deliveries.Where(read => read.Scope == Unqualified).Take(3).ToArray();
            Require(deliveryPass.Length == 3 && deliveryPass[0].After is null && deliveryPass[1].After is not null &&
                    deliveryPass[2].After is null &&
                    deliveryPass[0].Through == deliveryPass[1].Through &&
                    deliveryPass[2].Through.AcceptedAtUtcTicks > deliveryPass[1].Through.AcceptedAtUtcTicks,
                "a fixed tail ends a pass despite sustained full live pages and an older failed acknowledgement is retried");
            Require(log.Messages.Any(message => message.Contains("superseded", StringComparison.Ordinal)) &&
                    log.Messages.Any(message => message.Contains("different durable intent", StringComparison.Ordinal)) &&
                    log.Messages.Any(message => message.Contains("tenant or exact target", StringComparison.Ordinal)),
                "superseded, conflicted and wrong-tenant controls have distinct diagnostics");
            Assert.Contains(log.Warnings, warning => warning is InvalidDataException);
            await fixture.RepeatControl.Task.WaitAsync(deadline.Token);
            Require(fixture.Controls.Take(3).SequenceEqual([(Unqualified, (string?)null), (Unqualified, "second-page"), (Unqualified, (string?)null)]) &&
                    fixture.ControlAttempts == 2 && fixture.ControlWrites == 1 && fixture.StopAttempts == 2,
                "a fresh control sweep retries an earlier failed control and replays an existing receipt without another write");
        }
        finally
        {
            await count.CancelAsync();
            await running.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Require(fixture.ReceiptDeletions.Select(deletion => deletion.Scope).ToHashSet().SetEquals([Unqualified, Named]) &&
                fixture.ReceiptDeletions.TrueForAll(deletion => clock.GetUtcNow() - deletion.RetiredBefore >= TimeSpan.FromDays(7)),
            "the receipts of runs deleted more than a week ago are deleted in both ledgers");
        Require(log.Errors.IsEmpty, "ordinary cancellation does not report a schedule fault");
        var failure = new InvalidOperationException("Reading the reconciliation clock failed.");
        var faulted = new EngineScheduleReconciliationWorker(runtime.GetRequiredService<IServiceScopeFactory>(), Named,
            ContractScopes.Bind("default"), EngineHostCapabilities.All, SelectSchedules, provider,
            _ => ValueTask.FromResult(Now.ToUnixTimeMilliseconds()), new FailingTimestampClock(failure), log);
        await faulted.RunAsync(deadline.Token);
        Require(log.Errors.TryDequeue(out var reported) && ReferenceEquals(reported, failure),
            "an escaping schedule fault is reported immediately, without waiting for shell shutdown");

        static Native.NativeSchedule[] SelectSchedules(Native.Workflow workflow) =>
            Compiled.InstalledServing().SchedulesOf(workflow);

        RuntimeScheduleOccurrence Offer(TriggerScope scope, long generation) =>
            new(scope, Key, Schedule.Id, "Green", "publication", 1, generation, Timer, Now, Now.AddMinutes(1),
                executable.Identity, "trigger", JsonSerializer.Serialize(pinned));

        ValueTask<ContractAdmission> Apply(RuntimeScheduleControl control, ScheduleHeader? header, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (control == active)
            {
                Require(header is { Revision: 4, Authority: not null }, "active control must bind the exact scoped start");
                fixture.Header = header;
                if (++fixture.ControlAttempts > 1)
                {
                    fixture.RepeatControl.TrySetResult();
                    return ValueTask.FromResult(new ContractAdmission(AdmissionOutcome.Duplicate));
                }
                fixture.ControlWrites++;
                return ValueTask.FromResult(new ContractAdmission(AdmissionOutcome.Accepted));
            }
            Require(header is null, "Stop has no managed start header");
            if (control == stop && ++fixture.StopAttempts == 1)
                throw new IOException("the first stop apply failed before acknowledgement");
            return ValueTask.FromResult(new ContractAdmission(AdmissionOutcome.Refused,
                Reason: control == stop ? RefusalReason.StaleSelection : RefusalReason.Conflict));
        }

        ValueTask<ContractAdmission> Admit(RuntimeScheduleOccurrence item, StartSpec start, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Require((item == older || item == named) && start == pinned, "relay supplies the exact retained actor start");
            var attempts = fixture.Admissions.AddOrUpdate(item.Id, 1, (_, previous) => previous + 1);
            return ValueTask.FromResult(new ContractAdmission(attempts == 1 ? AdmissionOutcome.Accepted : AdmissionOutcome.Duplicate, Birth));
        }

        ValueTask<bool> Confirm(RuntimeScheduleOccurrence item, ActorRef actor, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Require(actor == Birth && (item == released || item == dependent), "retirement proof receives the exact immutable receipt and birth");
            fixture.Proofs.Add(item);
            return ValueTask.FromResult(item == released);
        }
    }

    private static async Task StopDuringMalformedVisitAsync(EngineScheduleReconciliationWorker worker, RecordingLogger log,
        Fixture fixture, CancellationTokenSource stop, CancellationToken deadline)
    {
        var observing = new AsyncLocal<bool>();
        InvalidDataException? malformedPin = null;
        EventHandler<FirstChanceExceptionEventArgs> stopOnMalformedPin = (_, args) =>
        {
            if (observing.Value && malformedPin is null &&
                args.Exception is InvalidDataException { Message: "A committed occurrence has an invalid pinned workflow start." } error)
            {
                malformedPin = error;
                stop.Cancel();
            }
        };

        // Request shutdown at the synchronous throw, before the worker classifies the failure.
        AppDomain.CurrentDomain.FirstChanceException += stopOnMalformedPin;
        observing.Value = true;
        try { await worker.RunAsync(stop.Token).WaitAsync(deadline); }
        finally
        {
            observing.Value = false;
            AppDomain.CurrentDomain.FirstChanceException -= stopOnMalformedPin;
        }

        Assert.NotNull(malformedPin);
        Assert.Empty(log.Errors);
        Assert.DoesNotContain(log.Warnings, warning => ReferenceEquals(warning, malformedPin));
        Assert.False(fixture.Admissions.ContainsKey(fixture.Malformed.Id));
        Assert.False(fixture.Marks.ContainsKey(fixture.Malformed.Id));
    }

    private static void Require(bool result, string name)
    {
        if (!result) throw new InvalidOperationException(name);
    }

    private sealed class Fixture(RuntimeScheduleControl active, RuntimeScheduleControl stop, RuntimeScheduleControl foreign,
        RuntimeScheduleOccurrence older, RuntimeScheduleOccurrence named, RuntimeScheduleOccurrence malformed,
        RuntimeScheduleOccurrence released, RuntimeScheduleOccurrence dependent)
    {
        internal RuntimeScheduleControl Active => active;
        internal RuntimeScheduleControl Stop => stop;
        internal RuntimeScheduleControl Foreign => foreign;
        internal RuntimeScheduleOccurrence Older => older;
        internal RuntimeScheduleOccurrence NamedOffer => named;
        internal RuntimeScheduleOccurrence Malformed => malformed;
        internal RuntimeScheduleOccurrence Released => released;
        internal RuntimeScheduleOccurrence Dependent => dependent;
        internal readonly List<(TriggerScope Scope, string? After)> Controls = [];
        internal readonly List<(TriggerScope Scope, RuntimeScheduleOccurrenceCursor? After, RuntimeScheduleOccurrenceCursor Through)> Deliveries = [];
        internal readonly HashSet<RuntimeScheduleOccurrence> Proofs = [];
        internal readonly HashSet<RuntimeScheduleOccurrence> Retirements = [];
        internal readonly List<(TriggerScope Scope, DateTimeOffset RetiredBefore)> ReceiptDeletions = [];
        internal readonly ConcurrentDictionary<string, int> Admissions = new();
        internal readonly ConcurrentDictionary<string, string> Marks = new();
        internal readonly TaskCompletionSource InitialPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource BoundedPageFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource RetryPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource RepeatControl = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ScheduleHeader? Header;
        internal RuntimeScheduleOccurrence? Accepted;
        internal bool LostMark;
        internal int PendingCount = 33;
        internal bool SawBoundedPage;
        internal int ControlAttempts;
        internal int ControlWrites;
        internal int StopAttempts;
        internal bool ControlContinuation;
    }

    private sealed class RuntimeLedger(Fixture fixture, Access access) : IRuntimeScheduleControlScanStore,
        IRuntimeScheduleOccurrenceDeliveryStore, IRuntimeScheduleOccurrenceRetirementStore, IRuntimeScheduleOccurrenceStore
    {
        private int _calls;

        public ValueTask<IRuntimeScheduleControlScanPage?> ReadScanPageAsync(TriggerScope scope, int limit,
            CancellationToken cancellationToken = default)
        {
            CheckScope(scope);
            fixture.Controls.Add((scope, fixture.ControlContinuation ? "second-page" : null));
            return ValueTask.FromResult<IRuntimeScheduleControlScanPage?>(fixture.ControlContinuation
                ? new ControlPage([fixture.Stop with { Revision = 2 }], false)
                : new ControlPage([fixture.Active, fixture.Stop, fixture.Foreign], true));
        }

        public ValueTask<bool> TryAdvanceScanAsync(TriggerScope scope, IRuntimeScheduleControlScanPage page,
            CancellationToken cancellationToken = default)
        {
            CheckScope(scope);
            Require(page.HasMore != fixture.ControlContinuation, "each attempted control page advances its own position");
            fixture.ControlContinuation = page.HasMore;
            return ValueTask.FromResult(true);
        }

        private sealed record ControlPage(IReadOnlyList<RuntimeScheduleControl> Items, bool HasMore) : IRuntimeScheduleControlScanPage;

        public ValueTask<RuntimeScheduleOccurrenceCursor?> ReadPendingTailAsync(TriggerScope scope, CancellationToken cancellationToken = default)
        {
            CheckScope(scope);
            if (scope != Named) return ValueTask.FromResult<RuntimeScheduleOccurrenceCursor?>(PendingAt(fixture.PendingCount).Cursor);
            if (fixture.SawBoundedPage) fixture.BoundedPageFinished.TrySetResult();
            return ValueTask.FromResult(fixture.Marks.ContainsKey(fixture.NamedOffer.Id) ? null : Cursor(fixture.NamedOffer));
        }

        public ValueTask<IReadOnlyList<RuntimeScheduleOccurrenceDelivery>> ListPendingAsync(TriggerScope scope, RuntimeScheduleOccurrenceCursor? after,
            int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<RuntimeScheduleOccurrenceDelivery>> ListPendingAsync(TriggerScope scope, RuntimeScheduleOccurrenceCursor? after,
            RuntimeScheduleOccurrenceCursor through, int limit, CancellationToken cancellationToken = default)
        {
            CheckScope(scope);
            fixture.Deliveries.Add((scope, after, through));
            if (scope == Named)
                return ValueTask.FromResult<IReadOnlyList<RuntimeScheduleOccurrenceDelivery>>([new(fixture.NamedOffer, Cursor(fixture.NamedOffer))]);

            fixture.PendingCount += limit;
            var live = Enumerable.Range(1, fixture.PendingCount).Select(PendingAt)
                .Where(item => after is null || item.Cursor.AcceptedAtUtcTicks > after.AcceptedAtUtcTicks)
                .Where(item => !fixture.Marks.ContainsKey(item.Occurrence.Id)).Take(limit).ToArray();
            var page = live.Where(item => item.Cursor.AcceptedAtUtcTicks <= through.AcceptedAtUtcTicks).ToArray();
            if (after is not null && page.Length < limit)
            {
                Require(live.Length == limit, "an unbounded query would still receive a full page from the changing ledger");
                fixture.SawBoundedPage = true;
            }
            return ValueTask.FromResult<IReadOnlyList<RuntimeScheduleOccurrenceDelivery>>(page);
        }

        private RuntimeScheduleOccurrenceDelivery PendingAt(int position)
        {
            var item = position switch
            {
                1 => fixture.Older,
                2 => fixture.Malformed,
                _ => fixture.Malformed with { ArmGeneration = 100 + position }
            };
            return new(item, new(Now.UtcTicks + position, item.Id));
        }

        public ValueTask MarkMaterializedAsync(RuntimeScheduleOccurrence occurrence, string actorReference, CancellationToken cancellationToken = default)
        {
            CheckScope(occurrence.Scope);
            if (occurrence == fixture.Older && !fixture.LostMark)
            {
                fixture.LostMark = true;
                throw new IOException("the first Runtime acknowledgement was lost");
            }
            Require(fixture.Marks.TryAdd(occurrence.Id, actorReference), "only an unacknowledged occurrence is marked");
            if (occurrence == fixture.Older) fixture.RetryPass.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> SkipAsync(RuntimeScheduleOccurrence occurrence, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>> ListMaterializedAsync(TriggerScope scope,
            RuntimeScheduleOccurrenceCursor? after, int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<RuntimeScheduleOccurrenceCursor?> ReadMaterializedTailAsync(TriggerScope scope, CancellationToken cancellationToken = default)
        {
            CheckScope(scope);
            var item = scope == Named ? fixture.Dependent : fixture.Released;
            return ValueTask.FromResult(fixture.Retirements.Contains(item) ? null : Cursor(item));
        }

        public ValueTask<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>> ListMaterializedAsync(TriggerScope scope,
            RuntimeScheduleOccurrenceCursor? after, RuntimeScheduleOccurrenceCursor through, int limit,
            CancellationToken cancellationToken = default)
        {
            CheckScope(scope);
            var item = scope == Named ? fixture.Dependent : fixture.Released;
            Require(through == Cursor(item), "retirement pages use the selected tail");
            return ValueTask.FromResult<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>>(
                fixture.Retirements.Contains(item) ? [] : [new(item, Birth.Id, Cursor(item))]);
        }

        public async ValueTask<bool> TryRetireAsync(RuntimeScheduleOccurrence occurrence, string actorReference,
            Func<RuntimeScheduleOccurrence, string, CancellationToken, ValueTask<bool>> confirmRetired, CancellationToken cancellationToken = default)
        {
            CheckScope(occurrence.Scope);
            var confirmed = await confirmRetired(occurrence, actorReference, cancellationToken);
            if (confirmed) fixture.Retirements.Add(occurrence);
            if (occurrence == fixture.Dependent) fixture.InitialPass.TrySetResult();
            return confirmed;
        }

        public ValueTask<int> DeleteRetiredAsync(TriggerScope scope, DateTimeOffset retiredBefore, int limit, CancellationToken cancellationToken = default)
        {
            CheckScope(scope);
            fixture.ReceiptDeletions.Add((scope, retiredBefore));
            return ValueTask.FromResult(0);
        }

        public async ValueTask<RuntimeScheduleAttemptOutcome> TryAcceptAsync(RuntimeScheduleOccurrence occurrence, WorkflowExecutableIdentity material,
            DateTimeOffset attemptDeadline, Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default)
        {
            CheckScope(occurrence.Scope);
            Require(material == occurrence.Executable && attemptDeadline == occurrence.AcceptBefore,
                "the worker hands the store the verified offer's material and deadline");
            Require(await readScheduleClock(cancellationToken) == Now, "the Runtime acceptor samples the live Foundation clock");
            fixture.Accepted = occurrence;
            return RuntimeScheduleAttemptOutcome.Accepted;
        }

        public ValueTask<RuntimeScheduleAttemptOutcome> TryHandoffAsync(RuntimeScheduleOccurrence origin, RuntimeScheduleOccurrence successor,
            WorkflowExecutableIdentity material, string continuity, DateTimeOffset attemptDeadline,
            Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        private void CheckScope(TriggerScope scope) =>
            Require(access.Current.RequireScope() == scope.Persistence && ++_calls == 1, "every Runtime operation uses a fresh bound shell scope");

        private static RuntimeScheduleOccurrenceCursor Cursor(RuntimeScheduleOccurrence occurrence) => new(Now.UtcTicks, occurrence.Id);
    }

    private sealed class Access : IPersistenceAccessContextBinder, IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current { get; private set; } = PersistenceAccessContext.Global;
        public void Bind(PersistenceAccessContext context) => Current = context;
    }

    private sealed class PulseClock : TimeProvider
    {
        private long _time;
        private PulseTimer? _timer;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => Now.AddTicks(GetTimestamp());
        public override long GetTimestamp() => Volatile.Read(ref _time);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            _timer = new PulseTimer(callback, state);

        internal void Advance(TimeSpan elapsed)
        {
            Interlocked.Add(ref _time, elapsed.Ticks);
            _timer?.Pulse();
        }

        private sealed class PulseTimer(TimerCallback tick, object? state) : ITimer
        {
            private TimerCallback? _tick = tick;
            internal void Pulse() => Volatile.Read(ref _tick)?.Invoke(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => _tick is not null;
            public void Dispose() => Interlocked.Exchange(ref _tick, null);
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class FailingTimestampClock(Exception failure) : TimeProvider
    {
        public override long GetTimestamp() => throw failure;
    }

    private sealed class RecordingLogger : ILogger<EngineScheduleReconciliationWorker>
    {
        internal readonly ConcurrentQueue<string> Messages = new();
        internal readonly ConcurrentQueue<Exception> Errors = new();
        internal readonly ConcurrentQueue<Exception> Warnings = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Enqueue(formatter(state, exception));
            if (logLevel == LogLevel.Error && exception is not null) Errors.Enqueue(exception);
            if (logLevel == LogLevel.Warning && exception is not null) Warnings.Enqueue(exception);
        }
    }
}
