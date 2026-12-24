using System.Net.Sockets;

namespace WorkflowBoard.Core.Services;

public static class Probe
{
    public static async Task<bool> PortAsync(int port, int timeoutMs = 400)
    {
        if (port <= 0) return false;
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch { return false; }
    }
}
