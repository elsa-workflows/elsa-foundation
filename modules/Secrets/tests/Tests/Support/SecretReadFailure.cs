using System.ComponentModel;
using System.Net.Sockets;
using Elsa.Secrets.Core.Resolution;
using static Elsa.Secrets.Core.Resolution.SecretResolutionFailureCode;

namespace Elsa.Secrets.Tests.Support;

// xUnit discovers the scenario name alone. Exception text varies by platform and can hide distinct provider codes.
internal sealed record SecretReadFailure(string Scenario, Func<Exception> CreateException, SecretResolutionFailureCode Expected)
{
    internal static SecretReadFailure[] Common(string detail) =>
    [
        new("I/O failure", () => new IOException(detail), StoreUnavailable),
        new("read timed out", () => new TimeoutException(detail), StoreUnavailable),
        new("connection refused", () => new SocketException((int)SocketError.ConnectionRefused), StoreUnavailable),
        new("store canceled its own read", () => new OperationCanceledException(detail), StoreUnavailable),
        new("provider marked the failure transient", () => new ProviderException(detail, isTransient: true), StoreUnavailable),
        new("provider wrapped a Windows timeout",
            () => new ProviderException(detail, innerException: new Win32Exception(258)), StoreUnavailable),
        new("invalid operation", () => new InvalidOperationException(detail), CorruptState),
        new("invalid argument", () => new ArgumentException(detail), CorruptState),
        new("unsupported operation", () => new NotSupportedException(detail), CorruptState)
    ];
}
