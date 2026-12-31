using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Connections.Tests;

/// <summary>Sends what the Connections operations log to one logger and drops the rest.</summary>
internal sealed class ConnectionsLoggerProvider(ILogger logger) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith("Elsa.Connections.", StringComparison.Ordinal) ? logger : NullLogger.Instance;

    public void Dispose()
    {
    }
}
