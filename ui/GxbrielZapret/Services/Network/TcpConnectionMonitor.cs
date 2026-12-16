using System.Net;
using System.IO;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace GxbrielZapret.Services.Network;

internal sealed record TcpConnection(int ProcessId, IPEndPoint Local, IPEndPoint Remote, string State);

internal static class TcpConnectionMonitor
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct Row
    {
        public uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort, Pid;
    }

    internal static int DecodePort(uint value) => (int)(((value & 0xff) << 8) | ((value >> 8) & 0xff));

    // Windows IPv4 owner-PID table. IPv6 is not included in this snapshot.
    public static IReadOnlyList<TcpConnection> Snapshot()
    {
        if (!OperatingSystem.IsWindows()) return [];
        int size = 0;
        uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
        if (result != 122 || size <= 0) throw new Win32Exception((int)result);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (size > 64 * 1024 * 1024) throw new InvalidDataException("TCP table too large.");
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, false, 2, 5, 0);
                if (result == 122) continue;
                if (result != 0) throw new Win32Exception((int)result);
                int count = Marshal.ReadInt32(buffer);
                int stride = Marshal.SizeOf<Row>();
                if (count < 0 || count > (size - 4) / stride) throw new InvalidDataException("Invalid TCP table.");
                var rows = new List<TcpConnection>(count);
                for (int i = 0; i < count; i++)
                {
                    var row = Marshal.PtrToStructure<Row>(IntPtr.Add(buffer, 4 + i * stride));
                    rows.Add(new((int)row.Pid, new IPEndPoint(new IPAddress(BitConverter.GetBytes(row.LocalAddress)), DecodePort(row.LocalPort)),
                        new IPEndPoint(new IPAddress(BitConverter.GetBytes(row.RemoteAddress)), DecodePort(row.RemotePort)),
                        row.State <= 12 ? ((System.Net.NetworkInformation.TcpState)row.State).ToString() : row.State.ToString()));
                }
                return rows;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new Win32Exception(122);
    }
}
