using System.Net;
using System.Net.Sockets;

namespace Elsa.Endurance.Cluster;

/// <summary>Finds a port for a program that must get the same one each time it starts.</summary>
internal static class FreePort
{
    public static int Find()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
