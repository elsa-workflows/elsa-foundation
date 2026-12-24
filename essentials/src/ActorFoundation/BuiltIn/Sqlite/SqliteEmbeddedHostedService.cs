using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Runtime.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Sqlite;

/// <summary>Runs an Embedded SQLite node for the lifetime of its application host.</summary>
/// <remarks>A node on its own runs no background jobs. <see cref="SqliteEngineStoreProvider"/> starts it with job workers.</remarks>
public sealed class SqliteEmbeddedHostedService : IEngineOwner
{
    private readonly NodeHostedService _service;

    /// <summary>Runs the installed SQLite kernel qualification format.</summary>
    public SqliteEmbeddedHostedService(string databasePath, string node, IActorType actor, Action<string> endProcess,
        LoopOptions? options = null, bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null)
        : this(new("SQLite embedded", node, endProcess, (options ?? new LoopOptions()).DisposeDeadline,
            (fault, escalate, token) => SqliteEmbeddedHosting.StartAsync(databasePath, node, actor, escalate, options, fenceInBatch, token, fault),
            logger))
    {
    }

    private readonly TimeSpan _disposeDeadline;
    private readonly ILogger? _logger;
    private SqliteEmbeddedHosting.SqliteDirectRequests? _requests;

    private SqliteEmbeddedHostedService(NodeHostedService service) => _service = service;

    private SqliteEmbeddedHostedService(Func<SqliteEmbeddedHostedService, NodeHostedService> service, TimeSpan disposeDeadline, ILogger? logger)
    {
        (_disposeDeadline, _logger) = (RuntimeNode.ValidDisposeDeadline(disposeDeadline), logger);
        _service = service(this);
    }

    /// <summary>Runs the shipped SQLite format, with an optional local reply edge for held callers.</summary>
    internal static SqliteEmbeddedHostedService ForFoundation(string databasePath, string node, Contract.IActorType actor,
        Action<string> endProcess, LoopOptions? options = null, bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null,
        SqliteEmbeddedHosting.SqliteDirectRequests? requests = null, Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null) =>
        ForShipped(node, actor, endProcess, options, fenceInBatch, logger, () => (databasePath, requests), retentionWindow);

    internal static SqliteEmbeddedHostedService ForShipped(string node, Contract.IActorType actor,
        Action<string> endProcess, LoopOptions? options, bool fenceInBatch, ILogger<SqliteEmbeddedHostedService>? logger,
        Func<(string Path, SqliteEmbeddedHosting.SqliteDirectRequests? Requests)> bind, Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null,
        Contract.IActorType? auxiliaryActor = null, ProtectChildBirthsAsync? protectChildBirths = null, InlineRootRequests? inlineStarts = null) =>
        new(hosted => new NodeHostedService("SQLite embedded", node, endProcess, (options ?? new LoopOptions()).DisposeDeadline,
            (fault, escalate, token) =>
            {
                var (path, requests) = bind();
                Volatile.Write(ref hosted._requests, requests);
                return SqliteEmbeddedHosting.StartFoundationAsync(path, node, actor, escalate, options,
                    fenceInBatch, token, fault, requests, retentionWindow, auxiliaryActor, protectChildBirths, inlineStarts,
                    jobWorkers: hosted.JobWorkers);
            }, logger), (options ?? new LoopOptions()).DisposeDeadline, logger);

    /// <summary>Runs the background jobs of this store. Set it before the start.</summary>
    internal JobWorkers? JobWorkers { get; set; }

    /// <summary>The shutdown fault, if any, or the last fault recorded by the node.</summary>
    public Exception? LastError => _service.LastError;

    public Task StartAsync(CancellationToken cancellationToken) => _service.StartAsync(cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try { await _service.StopAsync(cancellationToken); }
        finally { await SettleRepliesAsync(cancellationToken); }
    }

    public async ValueTask DisposeAsync()
    {
        try { await _service.DisposeAsync(); }
        finally
        {
            using var deadline = new CancellationTokenSource(_disposeDeadline);
            await SettleRepliesAsync(deadline.Token);
        }
    }

    // A reply write abandoned by its caller can still hold the file until SQLite rolls it back (#6830).
    // Wait for it, so a stopped owner leaves the file closed for deletion or a successor.
    private async Task SettleRepliesAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _requests) is not { } requests) return;
        try { await requests.WhenAbandonedWritesSettledAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning("The SQLite owner stopped before its abandoned reply writes released the file.");
        }
    }
}
