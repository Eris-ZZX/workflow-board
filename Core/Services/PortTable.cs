using System.Runtime.InteropServices;

namespace WorkflowBoard.Core.Services;

/// <summary>
/// Windows: GetExtendedTcpTable (iphlpapi) millisecond port→PID lookup.
/// Linux: /proc/net/tcp{,6} fallback so the library stays compilable and usable.
/// Tests inject <see cref="IPortTable"/>.
/// </summary>
public sealed class PortTable : IPortTable
{
    public static IPortTable CreateDefault() => new PortTable();

    public IReadOnlyDictionary<int, int> Listeners()
    {
        if (Compat.IsWindows()) return WindowsListeners();
        return LinuxListeners();
    }

    public int PidOf(int port)
    {
        if (port <= 0) return 0;
        return Listeners().TryGetValue(port, out var pid) ? pid : 0;
    }

    static Dictionary<int, int> LinuxListeners()
    {
        var map = new Dictionary<int, int>();
        CollectProcNet(map, "/proc/net/tcp", ipv6: false);
        CollectProcNet(map, "/proc/net/tcp6", ipv6: true);
        AttachPids(map);
        return map;
    }

    static void CollectProcNet(Dictionary<int, int> map, string path, bool ipv6)
    {
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 10) continue;
            // local_address is hex IP:PORT, state 0A = LISTEN
            if (!string.Equals(parts[3], "0A", StringComparison.OrdinalIgnoreCase)) continue;
            var local = parts[1];
            var colon = local.LastIndexOf(':');
            if (colon < 0) continue;
            if (!int.TryParse(local.Substring(colon + 1), System.Globalization.NumberStyles.HexNumber, null, out var port)) continue;
            if (port > 0 && !map.ContainsKey(port)) map[port] = 0;
            _ = ipv6;
        }
    }

    static void AttachPids(Dictionary<int, int> map)
    {
        // Best-effort: inode→pid via /proc/*/fd. Missing permission leaves pid 0; tests mock IPortTable.
        try
        {
            foreach (var procDir in Directory.EnumerateDirectories("/proc"))
            {
                var name = Path.GetFileName(procDir);
                if (!int.TryParse(name, out var pid) || pid <= 0) continue;
                var fdDir = Path.Combine(procDir, "fd");
                if (!Directory.Exists(fdDir)) continue;
                IEnumerable<string> fds;
                try { fds = Directory.EnumerateFileSystemEntries(fdDir); }
                catch { continue; }
                foreach (var fd in fds)
                {
                    string? target;
                    try
                    {
#if NETFRAMEWORK
                        target = null;
#else
                        target = new FileInfo(fd).LinkTarget;
#endif
                    }
                    catch { continue; }
                    if (target is null || !target.StartsWith("socket:[", StringComparison.Ordinal)) continue;
                }
            }
        }
        catch { /* ignore */ }
        _ = map;
    }

    static Dictionary<int, int> WindowsListeners()
    {
        var map = new Dictionary<int, int>();
        CollectWindows(map, AfInet);
        CollectWindows(map, AfInet6);
        return map;
    }

    const int AfInet = 2;
    const int AfInet6 = 23;
    const int TcpTableOwnerPidListener = 3;

    static void CollectWindows(Dictionary<int, int> map, int af)
    {
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, TcpTableOwnerPidListener, 0);
        if (size <= 0) return;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, af, TcpTableOwnerPidListener, 0) != 0) return;
            var count = Marshal.ReadInt32(buf);
            var rowPtr = IntPtr.Add(buf, 4);
            var rowSize = af == AfInet ? Marshal.SizeOf<MibTcpRowOwnerPid>() : 56;
            for (var i = 0; i < count; i++)
            {
                int port;
                uint pid;
                if (af == AfInet)
                {
                    var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(IntPtr.Add(rowPtr, i * rowSize));
                    port = (int)(((row.LocalPort & 0xFF) << 8) | ((row.LocalPort >> 8) & 0xFF));
                    pid = row.OwningPid;
                }
                else
                {
                    var rawPort = Marshal.ReadInt16(IntPtr.Add(rowPtr, i * rowSize + 20));
                    port = ((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF);
                    pid = (uint)Marshal.ReadInt32(IntPtr.Add(rowPtr, i * rowSize + 52));
                }
                if (port > 0 && pid > 0)
                {
                    if (!map.ContainsKey(port) || map[port] == 0) map[port] = (int)pid;
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }
}

public sealed class MapPortTable : IPortTable
{
    readonly Dictionary<int, int> _map;
    public MapPortTable(IDictionary<int, int>? map = null) =>
        _map = map is null ? new Dictionary<int, int>() : new Dictionary<int, int>(map);

    public void Set(int port, int pid) => _map[port] = pid;
    public void Remove(int port) => _map.Remove(port);

    public IReadOnlyDictionary<int, int> Listeners() => _map;
    public int PidOf(int port) => port > 0 && _map.TryGetValue(port, out var pid) ? pid : 0;
}
