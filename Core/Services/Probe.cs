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
#if NETFRAMEWORK
            var connectTask = client.ConnectAsync("127.0.0.1", port);
            var finished = await Task.WhenAny(connectTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (finished != connectTask)
            {
                try { client.Close(); } catch { /* timeout */ }
                return false;
            }
            await connectTask.ConfigureAwait(false);
#else
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
#endif
            return client.Connected;
        }
        catch { return false; }
    }
}
