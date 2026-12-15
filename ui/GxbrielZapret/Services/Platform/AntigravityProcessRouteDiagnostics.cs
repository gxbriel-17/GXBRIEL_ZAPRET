using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace GxbrielZapret.Services.Platform;

public sealed record AntigravityProcessRouteEvidence(
    string Code,
    int ProcessCount,
    int ActiveWebConnections,
    IReadOnlyDictionary<string, int> ConnectionsByInterface)
{
    public bool Verified => Code == "PROCESS_ROUTE_VERIFIED";
    public string Summary => Code switch
    {
        "MULTIPLE_INSTALLATIONS" => "Найдено несколько установок; для проверки маршрута нужно выбрать одну.",
        "APP_NOT_RUNNING" => "Выбранная установка Antigravity сейчас не запущена.",
        "NO_ACTIVE_WEB" => "Процессы Antigravity запущены, но активных исходящих TCP-соединений на порты 80/443 сейчас нет.",
        "PROCESS_ROUTE_VERIFIED" => $"Для процессов выбранной установки проверены маршруты {ActiveWebConnections} активных TCP-соединений на порты 80/443; интерфейсы Windows: " +
            string.Join(", ", ConnectionsByInterface.OrderBy(x => x.Key).Select(x => $"{x.Key} ({x.Value})")) + ". Содержимое соединений и ответ модели не проверялись.",
        "PROCESS_ROUTE_PARTIAL" => "Для части активных соединений процесса Windows не смогла определить маршрут; непроверенные соединения не засчитаны.",
        _ => "Маршрут процесса не проверен."
    };
}

/// <summary>Observes active IPv4 and IPv6 TCP web connections owned by the selected Antigravity installation.</summary>
public static class AntigravityProcessRouteDiagnostics
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int TcpStateEstablished = 5;
    private const int ErrorInsufficientBuffer = 122;

    internal sealed record TcpRow(int ProcessId, IPAddress RemoteAddress, ushort RemotePort);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr tcpTable, ref int size, bool order, int addressFamily, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetBestInterfaceEx(IntPtr destinationAddress, out uint interfaceIndex);

    public static AntigravityProcessRouteEvidence Inspect(string? installationRoot = null)
    {
        IReadOnlyList<string> roots;
        try
        {
            roots = string.IsNullOrWhiteSpace(installationRoot)
                ? AntigravityDiscovery.FindInstallations()
                : [Path.GetFullPath(installationRoot)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new("INSTALLATION_NOT_FOUND", 0, 0, new Dictionary<string, int>()); }
        if (roots.Count == 0) return new("INSTALLATION_NOT_FOUND", 0, 0, new Dictionary<string, int>());
        if (roots.Count > 1) return new("MULTIPLE_INSTALLATIONS", 0, 0, new Dictionary<string, int>());

        string root = Path.GetFullPath(roots[0]).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var processIds = new HashSet<int>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    string? path = process.MainModule?.FileName;
                    if (path is not null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) processIds.Add(process.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        if (processIds.Count == 0) return new("APP_NOT_RUNNING", 0, 0, new Dictionary<string, int>());

        List<TcpRow> rows;
        try
        {
            rows = GetEstablishedRows()
                .Where(row => processIds.Contains(row.ProcessId) && row.RemotePort is 80 or 443 && IsPublicUnicast(row.RemoteAddress))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        { return new("ROUTE_TABLE_UNAVAILABLE", processIds.Count, 0, new Dictionary<string, int>()); }
        if (rows.Count == 0) return new("NO_ACTIVE_WEB", processIds.Count, 0, new Dictionary<string, int>());

        var byInterface = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int routed = 0;
        foreach (TcpRow row in rows)
        {
            string? alias = ResolveRouteInterfaceName(row.RemoteAddress);
            if (alias is null) continue;
            byInterface[alias] = byInterface.GetValueOrDefault(alias) + 1;
            routed++;
        }
        string code = routed == rows.Count ? "PROCESS_ROUTE_VERIFIED" : "PROCESS_ROUTE_PARTIAL";
        return new(code, processIds.Count, routed, byInterface);
    }

    public static string? ResolveRouteInterfaceName(IPAddress address)
    {
        if (!TryGetRouteInterfaceIndex(address, out uint index)) return null;
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                IPInterfaceProperties properties = adapter.GetIPProperties();
                int? adapterIndex = address.AddressFamily == AddressFamily.InterNetwork
                    ? properties.GetIPv4Properties()?.Index
                    : properties.GetIPv6Properties()?.Index;
                if (adapterIndex == index) return adapter.Name;
            }
            catch (NetworkInformationException) { }
        }
        return $"ifIndex {index}";
    }

    public static uint? ResolveRouteInterfaceIndex(IPAddress address) =>
        TryGetRouteInterfaceIndex(address, out uint index) ? index : null;

    private static List<TcpRow> GetEstablishedRows() => ReadTcp4Rows().Concat(ReadTcp6Rows()).ToList();

    private static List<TcpRow> ReadTcp4Rows()
    {
        IntPtr table = AllocateTcpTable(AfInet, out int size);
        try
        {
            uint result = GetExtendedTcpTable(table, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
            if (result != 0) throw new IOException("Windows не вернула таблицу TCP/IPv4-процессов.");
            int count = Marshal.ReadInt32(table);
            if (count < 0 || count > (size - 4) / 24) throw new InvalidDataException("Таблица TCP/IPv4-процессов повреждена.");
            var rows = new List<TcpRow>(count);
            for (int i = 0; i < count; i++)
            {
                int offset = 4 + i * 24;
                byte[] row = new byte[24];
                Marshal.Copy(IntPtr.Add(table, offset), row, 0, row.Length);
                if (TryParseTcp4Row(row, out TcpRow? parsed) && parsed is not null) rows.Add(parsed);
            }
            return rows;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    private static List<TcpRow> ReadTcp6Rows()
    {
        IntPtr table = AllocateTcpTable(AfInet6, out int size);
        try
        {
            uint result = GetExtendedTcpTable(table, ref size, false, AfInet6, TcpTableOwnerPidAll, 0);
            if (result != 0) throw new IOException("Windows не вернула таблицу TCP/IPv6-процессов.");
            int count = Marshal.ReadInt32(table);
            const int rowSize = 56;
            if (count < 0 || count > (size - 4) / rowSize) throw new InvalidDataException("Таблица TCP/IPv6-процессов повреждена.");
            var rows = new List<TcpRow>(count);
            for (int i = 0; i < count; i++)
            {
                int offset = 4 + i * rowSize;
                byte[] row = new byte[rowSize];
                Marshal.Copy(IntPtr.Add(table, offset), row, 0, row.Length);
                if (TryParseTcp6Row(row, out TcpRow? parsed) && parsed is not null) rows.Add(parsed);
            }
            return rows;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    internal static bool TryParseTcp4Row(ReadOnlySpan<byte> row, out TcpRow? parsed)
    {
        parsed = null;
        if (row.Length < 24 || BinaryPrimitives.ReadUInt32LittleEndian(row) != TcpStateEstablished) return false;
        byte[] address = row.Slice(12, 4).ToArray();
        ushort port = BinaryPrimitives.ReadUInt16BigEndian(row.Slice(16, 2));
        int processId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(20, 4)));
        parsed = new TcpRow(processId, new IPAddress(address), port);
        return true;
    }

    internal static bool TryParseTcp6Row(ReadOnlySpan<byte> row, out TcpRow? parsed)
    {
        parsed = null;
        if (row.Length < 56 || BinaryPrimitives.ReadUInt32LittleEndian(row) != TcpStateEstablished) return false;
        byte[] address = row.Slice(28, 16).ToArray();
        long scopeId = BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(44, 4));
        ushort port = BinaryPrimitives.ReadUInt16BigEndian(row.Slice(48, 2));
        int processId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(52, 4)));
        parsed = new TcpRow(processId, new IPAddress(address, scopeId), port);
        return true;
    }
    private static IntPtr AllocateTcpTable(int addressFamily, out int size)
    {
        size = 0;
        uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, TcpTableOwnerPidAll, 0);
        if (result != ErrorInsufficientBuffer || size < 4) throw new IOException("Не удалось прочитать таблицу TCP-процессов.");
        return Marshal.AllocHGlobal(size);
    }

    private static bool TryGetRouteInterfaceIndex(IPAddress address, out uint interfaceIndex)
    {
        interfaceIndex = 0;
        byte[] addressBytes = address.GetAddressBytes();
        bool isV4 = address.AddressFamily == AddressFamily.InterNetwork && addressBytes.Length == 4;
        bool isV6 = address.AddressFamily == AddressFamily.InterNetworkV6 && addressBytes.Length == 16;
        if (!isV4 && !isV6) return false;

        int length = isV4 ? 16 : 28;
        byte[] sockaddr = new byte[length];
        BinaryPrimitives.WriteUInt16LittleEndian(sockaddr, isV4 ? (ushort)AfInet : (ushort)AfInet6);
        addressBytes.CopyTo(sockaddr, isV4 ? 4 : 8);
        if (isV6 && address.ScopeId != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(sockaddr.AsSpan(24), checked((uint)address.ScopeId));

        IntPtr nativeDestination = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.Copy(sockaddr, 0, nativeDestination, length);
            uint status = GetBestInterfaceEx(nativeDestination, out interfaceIndex);
            return status == 0 && interfaceIndex > 0;
        }
        finally { Marshal.FreeHGlobal(nativeDestination); }
    }

    private static bool IsPublicUnicast(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return b.Length == 4 && b[0] is not (0 or 10 or 127) && b[0] < 224 &&
                !(b[0] == 100 && b[1] is >= 64 and <= 127) && !(b[0] == 169 && b[1] == 254) &&
                !(b[0] == 172 && b[1] is >= 16 and <= 31) && !(b[0] == 192 && b[1] == 168);
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback) ||
            address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal) return false;
        byte[] v6 = address.GetAddressBytes();
        return !(v6[0] == 0xfc || v6[0] == 0xfd) &&
            !(v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x0d && v6[3] == 0xb8);
    }
}
