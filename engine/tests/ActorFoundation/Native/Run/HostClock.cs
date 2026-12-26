namespace Kernel.Native.Run;

/// <summary>The clock of this process, in the milliseconds that the store uses.</summary>
internal static class HostClock
{
    internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
