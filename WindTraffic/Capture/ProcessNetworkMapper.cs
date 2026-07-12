using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

namespace WindTraffic.Capture;

/// <summary>
/// Maps local TCP/UDP ports to owning process names via Windows IP Helper API.
/// Supports both IPv4 and IPv6. Caches results; refresh is driven by the caller.
/// </summary>
public sealed class ProcessNetworkMapper
{
    private readonly object _lock = new();
    private Dictionary<(int Port, bool IsTcp, bool IsV6), string> _map = new();
    private readonly Dictionary<int, string> _processNameCache = new();

    public void Refresh()
    {
        var next = new Dictionary<(int Port, bool IsTcp, bool IsV6), string>();

        try { MergeTcpTable(next, af: AF_INET, isV6: false); } catch { /* defensive */ }
        try { MergeTcpTable(next, af: AF_INET6, isV6: true); } catch { /* defensive */ }
        try { MergeUdpTable(next, af: AF_INET, isV6: false); } catch { /* defensive */ }
        try { MergeUdpTable(next, af: AF_INET6, isV6: true); } catch { /* defensive */ }

        lock (_lock)
        {
            _map = next;
        }
    }

    public string Resolve(int localPort, bool isTcp, bool isV6 = false)
    {
        lock (_lock)
        {
            if (_map.TryGetValue((localPort, isTcp, isV6), out var name))
                return name;
            // Fallback: try other address family if exact miss (dual-stack sockets)
            if (_map.TryGetValue((localPort, isTcp, !isV6), out name))
                return name;
        }
        return "Unknown";
    }

    private void MergeTcpTable(Dictionary<(int, bool, bool), string> map, uint af, bool isV6)
    {
        int bufferSize = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, true, af, TCP_TABLE_OWNER_PID_ALL, 0);
        if (bufferSize <= 0) return;

        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            uint result = GetExtendedTcpTable(buffer, ref bufferSize, true, af, TCP_TABLE_OWNER_PID_ALL, 0);
            if (result != 0) return;

            int numEntries = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = buffer + 4;

            if (!isV6)
            {
                int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                for (int i = 0; i < numEntries; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr + i * rowSize);
                    int port = PortFromNetworkOrder(row.localPort);
                    if (port > 0)
                        map[(port, true, false)] = GetProcessName(row.owningPid);
                }
            }
            else
            {
                int rowSize = Marshal.SizeOf<MIB_TCP6ROW_OWNER_PID>();
                for (int i = 0; i < numEntries; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCP6ROW_OWNER_PID>(rowPtr + i * rowSize);
                    int port = PortFromNetworkOrder(row.localPort);
                    if (port > 0)
                        map[(port, true, true)] = GetProcessName(row.owningPid);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void MergeUdpTable(Dictionary<(int, bool, bool), string> map, uint af, bool isV6)
    {
        int bufferSize = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref bufferSize, true, af, UDP_TABLE_OWNER_PID, 0);
        if (bufferSize <= 0) return;

        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            uint result = GetExtendedUdpTable(buffer, ref bufferSize, true, af, UDP_TABLE_OWNER_PID, 0);
            if (result != 0) return;

            int numEntries = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = buffer + 4;

            if (!isV6)
            {
                int rowSize = Marshal.SizeOf<MIB_UDPROW_OWNER_PID>();
                for (int i = 0; i < numEntries; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_UDPROW_OWNER_PID>(rowPtr + i * rowSize);
                    int port = PortFromNetworkOrder(row.localPort);
                    if (port > 0)
                        map[(port, false, false)] = GetProcessName(row.owningPid);
                }
            }
            else
            {
                int rowSize = Marshal.SizeOf<MIB_UDP6ROW_OWNER_PID>();
                for (int i = 0; i < numEntries; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_UDP6ROW_OWNER_PID>(rowPtr + i * rowSize);
                    int port = PortFromNetworkOrder(row.localPort);
                    if (port > 0)
                        map[(port, false, true)] = GetProcessName(row.owningPid);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private string GetProcessName(int pid)
    {
        if (pid <= 0) return "System";

        lock (_processNameCache)
        {
            if (_processNameCache.TryGetValue(pid, out var cached))
                return cached;
        }

        string name = "Unknown";
        try
        {
            using var p = Process.GetProcessById(pid);
            name = string.IsNullOrEmpty(p.ProcessName) ? $"PID {pid}" : p.ProcessName;
        }
        catch
        {
            name = $"PID {pid}";
        }

        lock (_processNameCache)
        {
            _processNameCache[pid] = name;
            // Cap cache growth
            if (_processNameCache.Count > 2000)
                _processNameCache.Clear();
        }

        return name;
    }

    private static int PortFromNetworkOrder(uint portDword)
    {
        // Low 16 bits are port in network byte order
        ushort net = (ushort)(portDword & 0xFFFF);
        return (net >> 8) | ((net & 0xFF) << 8);
    }

    // --- P/Invoke ---

    private const uint AF_INET = 2;
    private const uint AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const int UDP_TABLE_OWNER_PID = 1;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable, ref int dwOutBufLen, bool sort,
        uint ipVersion, int tblClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable, ref int dwOutBufLen, bool sort,
        uint ipVersion, int tblClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint state;
        public uint localAddr;
        public uint localPort;
        public uint remoteAddr;
        public uint remotePort;
        public int owningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] localAddr;
        public uint localScopeId;
        public uint localPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] remoteAddr;
        public uint remoteScopeId;
        public uint remotePort;
        public uint state;
        public int owningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_UDPROW_OWNER_PID
    {
        public uint localAddr;
        public uint localPort;
        public int owningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_UDP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] localAddr;
        public uint localScopeId;
        public uint localPort;
        public int owningPid;
    }
}
