using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CShells;
using CShells.Configuration;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Etl.Core;
using Elsa.Etl.Core.Runtime;
using Elsa.Etl.Design;
using Elsa.Etl.Design.Stores;
using Elsa.Etl.Persistence.EntityFrameworkCore;
using Elsa.Etl.Persistence.EntityFrameworkCore.Entities;
using Elsa.Etl.Persistence.EntityFrameworkCore.Stores;
using Elsa.Etl.Runtime;
using Elsa.Etl.Runtime.Bindings;
using Elsa.Etl.Runtime.Execution;
using Elsa.Etl.Runtime.Hosting;
using Elsa.Etl.Runtime.Http;
using Elsa.Etl.Tests.Support;
using Elsa.Locking.FileSystem;
using Elsa.Persistence.EntityFramework;
using Elsa.Tasks;
using Elsa.Tasks.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Elsa.Etl.Tests;

/// <summary>The host, files and pipelines the ETL runtime journeys share. Each class is its own xUnit collection, so they run in parallel.</summary>
public abstract class EtlJourneyTestBase
{
    private protected static EtlInvocation ConnectorInvocation(EtlScope scope, string runId, EtlPipelineV2? pipeline = null)
    {
        var result = new EtlArtifactCompiler().Compile("orders", 1, pipeline ?? EtlV2TestPipelines.Create());
        Assert.Empty(result.Diagnostics);
        var artifact = Assert.IsType<EtlArtifact>(result.Artifact);
        Assert.Equal(EtlArtifactV2Json.FormatVersion, artifact.FormatVersion);
        return EtlRuntimeFixtures.Admission(runId, scope).Invocation with { Artifact = artifact };
    }

    private protected static async Task AssertNoFileWorkAsync(IServiceProvider services, IEtlRuntimeStore store, EtlInvocation invocation)
    {
        var scopeKey = EtlRuntimeIdentity.ScopeKey(invocation.Scope);
        var runKey = EtlRuntimeRecordCodec.EncodeIdentity(invocation.RunId, "run id");
        var db = services.GetRequiredService<EtlRuntimeDbContext>();
        Assert.Empty(await db.PreparedRuns.AsNoTracking().Where(row => row.ScopeKey == scopeKey && row.RunKey == runKey).ToListAsync());
        Assert.Empty(await db.Partitions.AsNoTracking().Where(row => row.ScopeKey == scopeKey && row.RunKey == runKey).ToListAsync());
        Assert.Empty(await db.Reservations.AsNoTracking().Where(row => row.ScopeKey == scopeKey && row.RunKey == runKey).ToListAsync());
        Assert.Empty(await db.Manifest.AsNoTracking().Where(row => row.ScopeKey == scopeKey && row.RunKey == runKey).ToListAsync());
        Assert.Null(await store.ClaimPreparationAsync(invocation.Scope, "v2-no-file-work"));
        Assert.Null(await store.ClaimPartitionAsync(invocation.Scope, invocation.RunId, "v2-no-file-work"));
    }

    private protected static void ConfigureConnectorBindings(EtlRuntimeFeature runtime, EtlScope scope, EtlHttpLoopbackServer endpoint,
        bool csvSource, bool httpMain, bool httpErrors)
    {
        if (!csvSource)
        {
            runtime.FileBindings.RemoveAll(binding => binding.Role == "Source");
            runtime.HttpBindings.Add(HttpBinding(scope, endpoint, "source", "Source", "/a", ["/a", "/b"],
                [new() { Id = "a", SeedUri = endpoint.CreateUri("/a").AbsoluteUri },
                 new() { Id = "b", SeedUri = endpoint.CreateUri("/b").AbsoluteUri }]));
        }
        if (httpMain)
        {
            runtime.FileBindings.RemoveAll(binding => binding.Role == "MainOutput");
            runtime.HttpBindings.Add(HttpBinding(scope, endpoint, "output", "MainOutput", "/output"));
        }
        if (httpErrors)
        {
            runtime.FileBindings.RemoveAll(binding => binding.Role == "ErrorOutput");
            runtime.HttpBindings.Add(HttpBinding(scope, endpoint, "errors", "ErrorOutput", "/errors"));
        }
    }

    private protected static EtlHostHttpBindingOptions HttpBinding(EtlScope scope, EtlHttpLoopbackServer endpoint,
        string alias, string role, string path, IList<string>? allowedPaths = null, IList<EtlHostHttpShardOptions>? shards = null) => new()
    {
        TenantId = scope.TenantId, PersistencePartition = scope.PersistencePartition, Alias = alias, Role = role,
        Revision = "v1", Endpoint = endpoint.CreateUri(path).AbsoluteUri, AllowHttp = true,
        AllowedPaths = allowedPaths ?? [path], Shards = shards ?? []
    };

    private protected static async Task<IReadOnlyList<JsonElement>> ReadConnectorRouteAsync(EtlHttpLoopbackServer endpoint,
        string directory, string path, bool http)
    {
        var result = new List<JsonElement>();
        if (http)
        {
            foreach (var request in endpoint.Requests.Where(request => request.Method == "POST" && request.RawTarget == path))
            {
                using var document = JsonDocument.Parse(request.Body);
                result.AddRange(document.RootElement.EnumerateArray().Select(value => value.Clone()));
            }
        }
        else
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl"))
                foreach (var line in await File.ReadAllLinesAsync(file))
                {
                    using var document = JsonDocument.Parse(line);
                    result.Add(document.RootElement.Clone());
                }
        }
        return result;
    }

    private protected const int Continuous1192FixturePort = 29196;

    private protected static async Task AssertAttemptCapacityHeldAsync(EtlAttemptBudget budget, EtlAttemptCharge capacity, CancellationToken deadline)
    {
        // One attempt slot remains available. Check each allowance separately so a correct slot
        // count or another held dimension cannot hide an early release of records or any byte budget.
        foreach (var charge in new EtlAttemptCharge[]
        {
            new(capacity.Records, 0, 0, 0), new(0, capacity.InputBytes, 0, 0),
            new(0, 0, capacity.LookupBytes, 0), new(0, 0, 0, capacity.OutputBytes)
        })
            await AssertAttemptChargeHeldAsync(budget, charge, deadline);
    }

    private protected static async Task AssertAttemptChargeHeldAsync(EtlAttemptBudget budget, EtlAttemptCharge charge, CancellationToken deadline)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        var pending = budget.AcquireAsync(charge, cancellation.Token).AsTask();
        if (pending.IsCompletedSuccessfully)
        {
            await using var unexpected = await pending;
            Assert.Fail("A live attempt released its capacity before the asserted unwind boundary.");
        }
        // AcquireAsync runs synchronously to its capacity wait: no sleep or scheduling-based negative.
        Assert.False(pending.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    private protected sealed class AttemptClock : TimeProvider
    {
        private long _ticks = DateTimeOffset.UtcNow.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref _ticks, elapsed.Ticks);
    }

    private protected static EtlPipelineV2 ContinuousPipeline(int pollIntervalSeconds)
    {
        var baseline = EtlV2TestPipelines.Create();
        return baseline with
        {
            Routes = new(new EtlJsonlDestination("output"), new EtlJsonlDestination("errors")),
            Continuous = new EtlContinuousRunPolicy(pollIntervalSeconds)
        };
    }

    private protected static async Task<EtlRunView?> FindRunAsync(IServiceProvider services, EtlScope scope, string runId)
    {
        await using var operation = services.CreateAsyncScope();
        return await operation.ServiceProvider.GetRequiredService<IEtlRuntimeStore>().FindRunAsync(scope, runId);
    }

    private protected static async Task<EtlRunCompletionOutcome> RequestCompletionAsync(IServiceProvider services, EtlScope scope, string runId)
    {
        await using var operation = services.CreateAsyncScope();
        return await operation.ServiceProvider.GetRequiredService<IEtlConnectorRuntimeStore>().RequestConnectorRunCompletionAsync(scope, runId);
    }

    /// <summary>Waits until every shard idles (cleared journal, scheduled poll, no lease) with the given accepted count.</summary>
    private protected static async Task WaitForIdleAsync(IServiceProvider services, EtlScope scope, string runId, long accepted, TimeSpan? timeout = null)
    {
        try
        {
            await WaitUntilAsync(async () =>
            {
                await using var operation = services.CreateAsyncScope();
                return await IsIdleAsync(operation.ServiceProvider.GetRequiredService<EtlRuntimeDbContext>(), scope, runId, accepted);
            }, timeout ?? TimeSpan.FromSeconds(30));
        }
        catch (TaskCanceledException exception)
        {
            // Name the state the run stopped in, so a timeout is diagnosable without rerunning.
            var run = await FindRunAsync(services, scope, runId);
            await using var operation = services.CreateAsyncScope();
            var partitions = await operation.ServiceProvider.GetRequiredService<EtlRuntimeDbContext>().ConnectorPartitions.AsNoTracking()
                .Select(row => new { row.PartitionOrdinal, Owned = row.Owner != null, row.NotBeforeUtcTicks, row.CurrentRequestSequence, row.OwedBatchId })
                .ToListAsync();
            throw new TimeoutException($"Run {runId} did not idle with {accepted} accepted: status {run?.Status}, accepted {run?.AcceptedRecords}, " +
                $"diagnostic {run?.TerminalResult?.Diagnostic?.Code}, partitions {string.Join("; ", partitions)}.", exception);
        }
    }

    private protected static async ValueTask<bool> IsIdleAsync(EtlRuntimeDbContext db, EtlScope scope, string runId, long accepted)
    {
        var scopeKey = EtlRuntimeIdentity.ScopeKey(scope);
        var runKey = EtlRuntimeRecordCodec.EncodeIdentity(runId, "run id");
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(row => row.ScopeKey == scopeKey && row.RunKey == runKey);
        var partitions = await db.ConnectorPartitions.AsNoTracking()
            .Where(row => row.ScopeKey == scopeKey && row.RunKey == runKey).ToListAsync();
        // Earlier requests keep their captured journals; only each shard's current request must be cleared.
        var current = await db.ConnectorHttpRequests.AsNoTracking()
            .Where(row => row.ScopeKey == scopeKey && row.RunKey == runKey && row.FetchJson != null)
            .Select(row => new { row.PartitionOrdinal, row.PageSequence }).ToListAsync();
        var journals = current.Count(request => partitions.Any(partition =>
            partition.PartitionOrdinal == request.PartitionOrdinal && partition.CurrentRequestSequence == request.PageSequence));
        return run?.AcceptedRecords == accepted && partitions.Count == 2 && journals == 0 &&
               partitions.All(row => row.NotBeforeUtcTicks is not null && row.Owner is null && row.OwedBatchId is null);
    }

    private protected static async Task WaitUntilAsync(Func<ValueTask<bool>> condition, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        while (!await condition())
            await Task.Delay(50, deadline.Token);
    }

    private protected static Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) => WaitUntilAsync(() => ValueTask.FromResult(condition()), timeout);

    private protected static string[] ReadJsonlNames(string directory) => Directory.EnumerateFiles(directory, "*.jsonl")
        .SelectMany(File.ReadAllLines).Where(line => line.Length > 0)
        .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("name").GetString()!).Order().ToArray();

    /// <summary>A loopback cursor feed: <c>?cursor=n</c> returns the shard's records after position n.</summary>
    private protected sealed class CursorFeed
    {
        private readonly ConcurrentDictionary<string, List<(long Id, string? Name)>> _shards = new();
        private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _requestTimes = new();
        private readonly ConcurrentDictionary<string, HeldPoll> _held = new();
        private int _caughtUp;
        private int _requests;

        public bool MoveEmptyCursor { get; init; }
        /// <summary>At most this many records per page, so a backlog spans many pages (spec 1196).</summary>
        public int PageSize { get; init; } = int.MaxValue;
        public int CaughtUpResponses => Volatile.Read(ref _caughtUp);
        public int Requests => Volatile.Read(ref _requests);

        public IReadOnlyList<DateTimeOffset> RequestTimes(string shard)
        {
            var times = _requestTimes.GetOrAdd(shard, _ => []);
            lock (times) return times.ToArray();
        }

        public void Append(string shard, long id, string? name)
        {
            var records = _shards.GetOrAdd(shard, _ => []);
            lock (records) records.Add((id, name));
        }

        public HeldPoll Hold(string shard) => _held.GetOrAdd(shard, _ => new HeldPoll());

        public async ValueTask<EtlHttpLoopbackResponse> RespondAsync(EtlHttpLoopbackRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            var target = new Uri(new Uri("http://feed"), request.RawTarget);
            var shard = target.AbsolutePath.TrimStart('/');
            var times = _requestTimes.GetOrAdd(shard, _ => []);
            lock (times) times.Add(DateTimeOffset.UtcNow);
            var query = System.Web.HttpUtility.ParseQueryString(target.Query);
            var cursor = long.TryParse(query["cursor"], out var parsed) ? parsed : 0;
            var records = _shards.GetOrAdd(shard, _ => []);
            (long Id, string? Name)[] page;
            lock (records) page = records.Skip((int)Math.Min(cursor, records.Count)).Take(PageSize).ToArray();
            var response = Page(page, cursor);
            // The answer is fixed before a held poll waits, as a real request reads the feed before replying.
            if (_held.TryRemove(shard, out var held))
            {
                held.Started.TrySetResult();
                await held.Release.Task.WaitAsync(cancellationToken);
            }
            return response;
        }

        private EtlHttpLoopbackResponse Page((long Id, string? Name)[] page, long cursor)
        {
            if (page.Length == 0)
            {
                if (MoveEmptyCursor)
                    return new(200, $"{{\"records\":[],\"next\":\"{cursor + 1}\"}}");
                Interlocked.Increment(ref _caughtUp);
                return new(200, $"{{\"records\":[],\"next\":{(cursor == 0 ? "null" : $"\"{cursor}\"")}}}");
            }
            var body = string.Join(',', page.Select(record =>
                $"{{\"id\":{record.Id},\"name\":{(record.Name is null ? "null" : $"\"{record.Name}\"")}}}"));
            return new(200, $"{{\"records\":[{body}],\"next\":\"{cursor + page.Length}\"}}");
        }
    }

    private protected sealed class HeldPoll
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private protected const string CsvJourneySource = "id,name\n1,Ada\n2,skip\n99,unknown\n3,Bram\n";

    private protected static EtlPipelineV2 CsvRoutePipeline(string sourceKind, bool csvErrors, bool csvMain = true)
    {
        var baseline = EtlV2TestPipelines.Create();
        EtlSource source = sourceKind switch
        {
            "csv" => new EtlCsvSource("source", EtlTestPipelines.Create().SourceSchema),
            "jsonl" => new EtlJsonlSource("source", [new EtlJsonField("id", "/id", EtlColumnType.Int64, Required: true),
                new EtlJsonField("name", "/name", EtlColumnType.String, Required: true)]),
            _ => baseline.Source
        };
        return baseline with
        {
            Source = source,
            Lookup = new("lookup", EtlTestPipelines.Create().LookupSchema, "id", "id"),
            Routes = new(csvMain ? new EtlCsvDestination("output") : new EtlJsonlDestination("output"),
                csvErrors ? new EtlCsvDestination("errors") : new EtlJsonlDestination("errors")),
            Mapping = [new("name", EtlFieldOrigin.Source, "name"), new("category", EtlFieldOrigin.Lookup, "category")],
            Filters = [new("name", EtlComparison.NotEqual, JsonSerializer.SerializeToElement("skip"))],
            Limits = baseline.Limits with { FilePartitionCount = 2, MaxBatchRecords = 1 }
        };
    }

    private protected static void AssertReplacementWorker(EtlConnectorWorkerCheckpoint previous,
        EtlConnectorWorkerCheckpoint recovered, EtlWorkerProcess survivor)
    {
        Assert.Equal(EtlConnectorWorkerGate.BeforeAcceptance, recovered.Gate);
        Assert.Equal(survivor.ProcessId, recovered.ProcessId);
        Assert.NotEqual(previous.ProcessId, recovered.ProcessId);
        Assert.NotEqual(Environment.ProcessId, recovered.ProcessId);
        Assert.Equal(previous.Lease.Scope, recovered.Lease.Scope);
        Assert.Equal(previous.Lease.RunId, recovered.Lease.RunId);
        Assert.Equal(previous.Lease.PartitionOrdinal, recovered.Lease.PartitionOrdinal);
        Assert.NotEqual(previous.Lease.Owner, recovered.Lease.Owner);
        Assert.True(recovered.Lease.Fence > previous.Lease.Fence);
    }

    private protected static async Task<EtlCachedHttpPage> ReadProcessPageAsync(IServiceProvider services, RuntimeFiles files,
        EtlInvocation invocation, CancellationToken cancellationToken)
    {
        await using var operation = services.CreateAsyncScope();
        var run = Assert.IsType<EtlConnectorRunView>(await operation.ServiceProvider.GetRequiredService<IEtlConnectorRuntimeStore>()
            .FindConnectorRunAsync(files.Scope, invocation.RunId, cancellationToken));
        var cache = new EtlHttpPageCache(files.SnapshotRoot, new(invocation, run.Bindings), 0);
        return Assert.IsType<EtlCachedHttpPage>(await cache.ReadAsync(0, new("page", null), cancellationToken));
    }

    private protected static async Task<HttpProcessState> ReadHttpProcessStateAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var operation = services.CreateAsyncScope();
        var db = operation.ServiceProvider.GetRequiredService<EtlRuntimeDbContext>();
        return new(await db.Runs.AsNoTracking().SingleAsync(cancellationToken),
            await db.ConnectorPartitions.AsNoTracking().SingleAsync(cancellationToken),
            await db.ConnectorBatches.AsNoTracking().SingleOrDefaultAsync(cancellationToken),
            await db.ConnectorHttpPages.AsNoTracking().SingleOrDefaultAsync(cancellationToken),
            await db.ConnectorHttpRequests.AsNoTracking().SingleAsync(cancellationToken));
    }

    private protected sealed record HttpProcessState(EtlRuntimeRunRecord Run, EtlConnectorPartitionRecord Partition,
        EtlConnectorBatchRecord? Batch, EtlConnectorHttpPageRecord? Page, EtlConnectorHttpRequestRecord Request);

    private protected static async Task<EtlRunView> AdmitAndWaitAsync(RuntimeFiles files, Microsoft.Extensions.Hosting.IHost host,
        EtlInvocation invocation, EtlStoreStatus expected = EtlStoreStatus.Applied)
    {
        await files.AdmitAsync(host, invocation, expected);
        return await files.WaitForTerminalAsync(host, invocation.RunId);
    }

    private protected static void ExecuteSql(string connectionString, string sql)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private protected static string[] QuerySql(string connectionString, string sql)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
            rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return rows.ToArray();
    }

    private protected sealed class RuntimeFiles : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "Elsa.Etl.RuntimeJourney", Guid.NewGuid().ToString("N"));
        private readonly List<IHost> _hosts = [];
        private readonly List<EtlWorkerProcess> _workers = [];
        private readonly HashSet<string> _workerRoles = new(StringComparer.Ordinal);
        private bool _retainEvidence;
        private readonly string _source;
        private readonly string _lookup;
        public EtlScope Scope { get; }
        public string SnapshotRoot => Path.Combine(_directory, "snapshots");
        public string OutputRoot => Path.Combine(_directory, "output");
        public string ErrorRoot => Path.Combine(_directory, "errors");

        public string RetainFailureEvidence()
        {
            _retainEvidence = true;
            return _directory;
        }

        public RuntimeFiles(string source, EtlScope? scope = null)
        {
            Scope = scope ?? new EtlScope(null, "runtime-journey");
            Directory.CreateDirectory(_directory);
            _source = Path.Combine(_directory, "source.csv");
            _lookup = Path.Combine(_directory, "lookup.csv");
            File.WriteAllText(_source, source, new UTF8Encoding(false));
            File.WriteAllText(_lookup, "id,category\n1,one\n2,two\n3,three\n", new UTF8Encoding(false));
        }

        public EtlInvocation Invocation(EtlPipeline pipeline, string runId = "run")
        {
            var artifact = Assert.IsType<EtlArtifact>(new EtlArtifactCompiler().Compile("orders", 1, pipeline).Artifact);
            return EtlRuntimeFixtures.Admission(runId, Scope).Invocation with { Artifact = artifact };
        }

        public async Task<IHost> StartHostAsync(EfMigratePolicy policy, bool includeBindings = true, bool useShell = false,
            string bindingRevision = "v1", IEtlResultDelivery? resultDelivery = null, int deliveryLeaseSeconds = 30, int maximumPageSize = 100,
            Action<IServiceCollection>? configureServices = null, Action<EtlRuntimeFeature>? configureRuntime = null)
        {
            var builder = Host.CreateApplicationBuilder();
            var runtime = new EtlRuntimeFeature
            {
                SnapshotRoot = SnapshotRoot,
                FileBindings = includeBindings ? [Binding("source", "Source", _source, bindingRevision), Binding("lookup", "Lookup", _lookup, bindingRevision),
                    Binding("output", "MainOutput", OutputRoot, bindingRevision), Binding("errors", "ErrorOutput", ErrorRoot, bindingRevision)] : []
            };
            configureRuntime?.Invoke(runtime);
            var persistence = new EtlRuntimeEntityFrameworkCoreFeature
            {
                ConnectionString = $"Data Source={Path.Combine(_directory, "runtime.db")};Pooling=False",
                DeliveryLeaseSeconds = deliveryLeaseSeconds,
                MaximumPageSize = maximumPageSize
            };
            if (useShell)
                builder.Services.AddCShells(shells => shells
                    .WithAssemblies(typeof(EtlRuntimeFeature).Assembly, typeof(EtlRuntimeEntityFrameworkCoreFeature).Assembly,
                        typeof(TasksFeature).Assembly, typeof(FileSystemLockingFeature).Assembly)
                    .AddShell("etl", shell => shell
                        .WithFeature<EtlRuntimeFeature>(feature =>
                        {
                            feature.SnapshotRoot = runtime.SnapshotRoot;
                            feature.FileBindings = runtime.FileBindings;
                            feature.HttpBindings = runtime.HttpBindings;
                        })
                        .WithFeature<EtlRuntimeEntityFrameworkCoreFeature>(feature => feature.ConnectionString = persistence.ConnectionString)
                        .WithFeature<FileSystemLockingFeature>(feature => feature.LocksFolderPath = Path.Combine(_directory, "locks"))));
            else
            {
                runtime.ConfigureServices(builder.Services);
                persistence.ConfigureServices(builder.Services);
            }
            if (resultDelivery is not null)
                builder.Services.AddSingleton<IEtlResultDelivery>(resultDelivery);
            configureServices?.Invoke(builder.Services);
            builder.Services.Configure<EfMigrateOptions>(options => options.Policy = policy);
            var host = builder.Build();
            _hosts.Add(host);
            await host.StartAsync();
            return host;
        }

        public Task AdmitAsync(IHost host, EtlInvocation invocation, EtlStoreStatus expected = EtlStoreStatus.Applied) =>
            AdmitAsync(host.Services, invocation, expected);

        public async Task<(IHost Host, EtlInvocation Invocation)> PrepareWorkerRunAsync(
            EtlPipeline pipeline, string runId, CancellationToken cancellationToken)
        {
            var host = await StartHostAsync(EfMigratePolicy.AutoMigrate);
            await host.Services.GetRequiredService<EtlRuntimeWorker>().StopAsync(cancellationToken);
            var invocation = Invocation(pipeline, runId);
            await using var operation = host.Services.CreateAsyncScope();
            var store = operation.ServiceProvider.GetRequiredService<IEtlRuntimeStore>();
            var execution = operation.ServiceProvider.GetRequiredService<EtlExecution>();
            Assert.Equal(EtlStoreStatus.Applied, (await execution.AdmitAsync(invocation, cancellationToken)).Status);
            var preparation = Assert.IsType<EtlPreparationLease>(
                await store.ClaimPreparationAsync(Scope, "fixture-preparation", cancellationToken));
            await execution.PrepareAsync(preparation, cancellationToken);
            return (host, invocation);
        }

        public async Task<EtlWorkerProcess> StartWorkerAsync(string role, CancellationToken cancellationToken,
            EtlWorkerWritePause writePause = EtlWorkerWritePause.None,
            EtlWorkerStoreGate storeGate = EtlWorkerStoreGate.BeforeAcceptance,
            IReadOnlyList<EtlHostHttpBindingOptions>? httpBindings = null,
            EtlConnectorWorkerGate connectorGate = EtlConnectorWorkerGate.None,
            IReadOnlyList<EtlHostSqlBindingOptions>? sqlBindings = null,
            IReadOnlyList<EtlHostRabbitMqBindingOptions>? rabbitMqBindings = null)
        {
            EtlWorkerProtocol.ValidateRole(role);
            if (!_workerRoles.Add(role))
                throw new InvalidOperationException("Each fixture worker requires a distinct role and journal.");
            Directory.CreateDirectory(Path.Combine(_directory, "journal"));
            var configurationPath = EtlWorkerProtocol.ConfigurationPath(_directory, role);
            var configuration = new EtlWorkerConfiguration(_directory, Scope,
                [Binding("source", "Source", _source, "v1"), Binding("lookup", "Lookup", _lookup, "v1"),
                    Binding("output", "MainOutput", OutputRoot, "v1"), Binding("errors", "ErrorOutput", ErrorRoot, "v1")],
                writePause, storeGate, httpBindings?.ToList(), connectorGate, sqlBindings?.ToList(), rabbitMqBindings?.ToList());
            if (httpBindings is not null)
                configuration.Bindings.RemoveAll(binding => httpBindings.Any(http => http.Role == binding.Role));
            await EtlWorkerProtocol.WriteConfigurationAsync(_directory, role, configuration, cancellationToken);
            var worker = new EtlWorkerProcess(_directory, configurationPath, role);
            _workers.Add(worker); // Retain ownership even when startup/readiness fails.
            await worker.StartAsync(cancellationToken);
            return worker;
        }

        public async Task AdmitAsync(IServiceProvider services, EtlInvocation invocation, EtlStoreStatus expected = EtlStoreStatus.Applied)
        {
            await using var operation = services.CreateAsyncScope();
            Assert.Equal(expected, (await operation.ServiceProvider.GetRequiredService<EtlExecution>().AdmitAsync(invocation)).Status);
        }

        public Task<EtlRunView> WaitForTerminalAsync(IHost host, string runId) => WaitForTerminalAsync(host.Services, runId);

        public async Task<EtlRunView> WaitForTerminalAsync(IServiceProvider services, string runId)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                await using var operation = services.CreateAsyncScope();
                var run = await operation.ServiceProvider.GetRequiredService<IEtlRuntimeStore>().FindRunAsync(Scope, runId, deadline.Token);
                if (run?.TerminalResult is not null)
                    return run;
                await Task.Delay(25, deadline.Token);
            }
        }

        public async Task<EtlRuntimeOutboxRecord?> ReadOutboxAsync(IServiceProvider services, string runId)
        {
            await using var operation = services.CreateAsyncScope();
            var scopeKey = EtlRuntimeIdentity.ScopeKey(Scope);
            var runKey = EtlRuntimeRecordCodec.EncodeIdentity(runId, "run id");
            return await operation.ServiceProvider.GetRequiredService<EtlRuntimeDbContext>().Outbox.AsNoTracking()
                .SingleOrDefaultAsync(row => row.ScopeKey == scopeKey && row.RunKey == runKey);
        }

        public async Task<EtlRuntimeOutboxRecord> WaitForOutboxAsync(IServiceProvider services, string runId,
            Func<EtlRuntimeOutboxRecord, bool> condition, CancellationToken cancellationToken)
        {
            while (true)
            {
                var row = await ReadOutboxAsync(services, runId);
                if (row is not null && condition(row))
                    return row;
                await Task.Delay(25, cancellationToken);
            }
        }

        public async Task<string> ReadRouteAsync(IReadOnlyList<EtlManifestEntry> manifest, EtlOutputRoute route)
        {
            var result = new StringBuilder();
            foreach (var entry in manifest.Where(entry => entry.Effect.Route == route))
            {
                var path = Path.Combine(route == EtlOutputRoute.Main ? OutputRoot : ErrorRoot, entry.Effect.Chunk.Key);
                var bytes = await File.ReadAllBytesAsync(path);
                Assert.Equal(entry.Effect.Chunk.ByteLength, bytes.LongLength);
                Assert.Equal(entry.Effect.Chunk.ContentHash, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
                result.Append(Encoding.UTF8.GetString(bytes));
            }
            return result.ToString();
        }

        public async Task StopHostAsync(IHost host)
        {
            await host.StopAsync();
            host.Dispose();
            _hosts.Remove(host);
        }

        private EtlHostFileBindingOptions Binding(string alias, string role, string path, string revision) => new()
        {
            TenantId = Scope.TenantId, PersistencePartition = Scope.PersistencePartition, Alias = alias,
            Role = role, Revision = revision, Path = path, IsCurrent = true,
            ExpectedSha256 = role is "Source" or "Lookup" ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() : null,
            ImmutableInput = role is "Source" or "Lookup", AtomicPublication = role is "MainOutput" or "ErrorOutput"
        };

        public async ValueTask DisposeAsync()
        {
            var failures = new List<Exception>();
            foreach (var worker in _workers.AsEnumerable().Reverse())
                try { await worker.DisposeAsync(); }
                catch (Exception exception) { failures.Add(exception); }
            foreach (var host in _hosts.ToArray())
                try { await StopHostAsync(host); }
                catch (Exception exception) { failures.Add(exception); }
            if (failures.Count > 0)
                throw new AggregateException($"Fixture cleanup failed; shared ETL state and worker logs remain at {_directory}.", failures);
            if (!_retainEvidence) Directory.Delete(_directory, recursive: true);
        }
    }

    private protected sealed class TestResultDelivery(EtlDeliveryDisposition? disposition) : IEtlResultDelivery
    {
        private readonly Channel<EtlDeliveryLease> _deliveries = Channel.CreateUnbounded<EtlDeliveryLease>();

        public ValueTask<EtlDeliveryDisposition?> DeliverAsync(EtlDeliveryLease delivery, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _deliveries.Writer.TryWrite(delivery);
            return ValueTask.FromResult(disposition);
        }

        public Task<EtlDeliveryLease> WaitForDeliveryAsync(CancellationToken cancellationToken = default) =>
            _deliveries.Reader.ReadAsync(cancellationToken).AsTask();
    }
}
