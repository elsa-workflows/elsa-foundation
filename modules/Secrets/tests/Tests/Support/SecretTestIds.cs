using System.Globalization;

namespace Elsa.Secrets.Tests.Support;

internal static class SecretTestIds
{
    private static long _next;

    public static string Next() => Interlocked.Increment(ref _next).ToString("D11", CultureInfo.InvariantCulture);
}
