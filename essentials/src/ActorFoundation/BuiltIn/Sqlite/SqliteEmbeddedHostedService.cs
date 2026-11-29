using Kernel.Durable;
using Kernel.Foundation.Hosting;
using Kernel.Runtime.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Sqlite;

/// <summary>Runs an Embedded SQLite node for the lifetime of its application host.</summary>
public sealed class SqliteEmbeddedHostedService : IHostedService, IAsyncDisposable
{
    private readonly NodeHostedService _service;

    /// <summary>Runs the installed SQLite kernel qualification format.</summary>
    public SqliteEmbeddedHostedService(string databasePath, string node, IActorType actor, Action<string> endProcess,
        LoopOptions? options = null, bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null)
        : this(new NodeHostedService("SQLite embedded", node, endProcess, (options ?? new LoopOptions()).DisposeDeadline,
            (fault, escalate, token) => SqliteEmbeddedHosting.StartAsync(databasePath, node, actor, escalate, options, fenceInBatch, token, fault),
            logger))
    {
    }

    private SqliteEmbeddedHostedService(NodeHostedService service) => _service = service;
    private SqliteEmbeddedHostedService(Func<SqliteEmbeddedHostedService, NodeHostedService> create) => _service = create(this);

    internal Action<string, string>? TerminalCommitted { get; set; }

    /// <summary>Runs the shipped SQLite format, with an optional local reply edge for held callers.</summary>
    internal static SqliteEmbeddedHostedService ForFoundation(string databasePath, string node, Contract.IActorType actor,
        Action<string> endProcess, LoopOptions? options = null, bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null,
        SqliteEmbeddedHosting.SqliteDirectRequests? requests = null, Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null) =>
        ForShipped(node, actor, endProcess, options, fenceInBatch, logger, () => (databasePath, requests), retentionWindow);

    internal static SqliteEmbeddedHostedService ForShipped(string node, Contract.IActorType actor,
        Action<string> endProcess, LoopOptions? options, bool fenceInBatch, ILogger<SqliteEmbeddedHostedService>? logger,
        Func<(string Path, SqliteEmbeddedHosting.SqliteDirectRequests? Requests)> bind, Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null,
        Contract.IActorType? auxiliaryActor = null, ProtectChildBirthsAsync? protectChildBirths = null, InlineRootRequests? inlineStarts = null) =>
        new(owner => new NodeHostedService("SQLite embedded", node, endProcess, (options ?? new LoopOptions()).DisposeDeadline,
            (fault, escalate, token) =>
            {
                var (path, requests) = bind();
                return SqliteEmbeddedHosting.StartFoundationAsync(path, node, actor, escalate, options,
                    fenceInBatch, token, fault, requests, retentionWindow, auxiliaryActor, protectChildBirths, inlineStarts, owner.TerminalCommitted);
            }, logger));

    /// <summary>The shutdown fault, if any, or the last fault recorded by the node.</summary>
    public Exception? LastError => _service.LastError;

    public Task StartAsync(CancellationToken cancellationToken) => _service.StartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => _service.StopAsync(cancellationToken);

    public ValueTask DisposeAsync() => _service.DisposeAsync();
}
