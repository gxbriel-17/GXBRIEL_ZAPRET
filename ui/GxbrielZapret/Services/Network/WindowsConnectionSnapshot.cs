using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

namespace GxbrielZapret.Services.Network;

internal sealed record ConnectionEndpoint(int ProcessId, string Protocol, string Local, string Remote, string State);
internal sealed record ConnectionSnapshot(IReadOnlyList<ConnectionEndpoint> Rows, IReadOnlyList<string> Warnings);
internal static class WindowsConnectionSnapshot
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    internal static ConnectionSnapshot Read()
    {
        var rows = new List<ConnectionEndpoint>();
        var warnings = new List<string>();
        void Capture(string name, Action read)
        {
            try { read(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or System.IO.IOException)
            { warnings.Add(name + ": " + ex.Message); }
        }
        Capture("TCP4", () =>
        {
            foreach (var tcp in TcpConnectionMonitor.Snapshot())
                rows.Add(new(tcp.ProcessId, "TCP4", tcp.Local.ToString(), tcp.Remote.ToString(), tcp.State));
        });
        Capture("TCP6", () => ReadTable(true, 23, 56, rows));
        Capture("UDP4", () => ReadTable(false, 2, 12, rows));
        Capture("UDP6", () => ReadTable(false, 23, 28, rows));
        return new(rows, warnings);
    }

    private static void ReadTable(bool tcp, int family, int stride, List<ConnectionEndpoint> rows)
    {
        uint Query(IntPtr ptr, ref int size) => tcp
            ? GetExtendedTcpTable(ptr, ref size, false, family, 5, 0)
            : GetExtendedUdpTable(ptr, ref size, false, family, 1, 0);
        int size = 0;
        uint result = Query(IntPtr.Zero, ref size);
        if (result != 122) throw new Win32Exception((int)result);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (size < 4 || size > 64 * 1024 * 1024) throw new InvalidOperationException("Invalid connection table size.");
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = Query(buffer, ref size);
                if (result == 122) continue;
                if (result != 0) throw new Win32Exception((int)result);
                int count = Marshal.ReadInt32(buffer);
                if (count < 0 || count > (size - 4) / stride) throw new InvalidOperationException("Invalid connection table.");
                var bytes = new byte[stride];
                for (int i = 0; i < count; i++)
                {
                    Marshal.Copy(IntPtr.Add(buffer, 4 + i * stride), bytes, 0, stride);
                    rows.Add(ParseRow(bytes, tcp, family == 23));
                }
                return;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new Win32Exception(122);
    }

    internal static ConnectionEndpoint ParseRow(byte[] bytes, bool tcp, bool ipv6)
    {
        uint U32(int offset) => BitConverter.ToUInt32(bytes, offset);
        string V6(int offset)
        {
            var address = bytes.AsSpan(offset, 16).ToArray();
            uint scope = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 16, 4));
            return new IPAddress(address, scope).ToString();
        }
        string Endpoint6(int offset) => "[" + V6(offset) + "]:" + TcpConnectionMonitor.DecodePort(U32(offset + 20));
        if (ipv6 && tcp)
        {
            uint state = U32(48);
            return new((int)U32(52), "TCP6", Endpoint6(0), Endpoint6(24),
                state <= 12 ? ((System.Net.NetworkInformation.TcpState)state).ToString() : state.ToString());
        }
        if (ipv6) return new((int)U32(24), "UDP6", Endpoint6(0), "", "Bound"); 
        return new((int)U32(8), "UDP4",
            new IPEndPoint(new IPAddress(bytes.AsSpan(0, 4)), TcpConnectionMonitor.DecodePort(U32(4))).ToString(), "", "Bound");
    }
}
