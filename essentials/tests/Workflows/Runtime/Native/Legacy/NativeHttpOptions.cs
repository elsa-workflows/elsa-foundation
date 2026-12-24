namespace Kernel.Native;

/// <summary>
/// The fixture host's outbound HTTP transport: the client it sends with, the most response bytes it
/// keeps, and how it turns a Connection name into credential headers, which never sit in the job's stored arguments.
/// The client must not follow redirects or keep cookies (for a <see cref="SocketsHttpHandler"/>: <c>AllowAutoRedirect</c>
/// and <c>UseCookies</c> false): a redirect would carry a Connection's headers to a host the partner names, and a cookie
/// one workflow's partner set would go out with another workflow's request.
/// </summary>
public sealed class NativeHttpOptions
{
    /// <summary>The default for <see cref="MaxResponseBytes"/>: 256 KiB.</summary>
    public const int DefaultMaxResponseBytes = 256 * 1_024;

    public HttpMessageInvoker? Client { get; init; }

    /// <summary>
    /// A client as the activity needs one: it follows no redirect, keeps no cookie, and has no timeout of its own, since the
    /// activity's Timeout and its job's deadline bound each call (an HttpClient's default 100 s would cut a longer one short).
    /// </summary>
    public static HttpClient CreateClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>A longer response body completes the activity on its ResponseTooLarge outcome, with no body.</summary>
    public int MaxResponseBytes { get; init; } = DefaultMaxResponseBytes;

    /// <summary>The credential headers for a Connection name, resolved when the job runs.</summary>
    public Func<string, CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>>? Connection { get; init; }

    /// <summary>Applies a bound Connection to the outgoing request in the current job's admitted tenant.</summary>
    public Func<HttpRequestMessage, string, string?, string, CancellationToken, ValueTask<INativeHttpConnectionMask?>>? ApplyConnection { get; init; }
}

/// <summary>Masks credential material from the resulting durable activity data for one HTTP attempt.</summary>
public interface INativeHttpConnectionMask : IDisposable
{
    string Mask(string value);
}

public static class NativeHttpFixture
{
    public static NativeExecutionOptions WithHttp(this NativeExecutionOptions options, NativeHttpOptions? http)
    {
        options.PrototypeBackgroundServices = http;
        options.ReadBackgroundTimeout = TestWf.ReadTimeout;
        return options;
    }
}
