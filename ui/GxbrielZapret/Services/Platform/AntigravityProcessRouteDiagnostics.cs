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
        "PROCESS_OWNER_UNVERIFIED" => "Windows не разрешила проверить путь одного из процессов Antigravity; маршрут не подтверждён.",
        "NO_ACTIVE_WEB" => "Процессы Antigravity запущены, но активных исходящих TCP-соединений на порты 80/443 сейчас нет.",
        "PROCESS_ROUTE_VERIFIED" => $"Для процессов выбранной установки проверены маршруты {ActiveWebConnections} активных TCP-соединений на порты 80/443 с учётом локальных адресов сокетов; интерфейсы Windows: " +
            string.Join(", ", ConnectionsByInterface.OrderBy(x => x.Key).Select(x => $"{x.Key} ({x.Value})")) + ". Содержимое соединений и ответ модели не проверялись.",
        "PROCESS_ROUTE_PARTIAL" => "Для части активных соединений или процессов Windows не смогла проверить путь/маршрут; непроверенные результаты не засчитаны.",
        _ => "Маршрут процесса не проверен."
    };
}

    /// <summary>Observes established IPv4/IPv6 TCP web connections owned by the selected install and resolves routes using each socket's local source address.</summary>
public static class AntigravityProcessRouteDiagnostics
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int TcpStateEstablished = 5;
    private const int ErrorInsufficientBuffer = 122;

    internal sealed record TcpRow(int ProcessId, IPAddress LocalAddress, IPAddress RemoteAddress, ushort RemotePort);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr tcpTable, ref int size, bool order, int addressFamily, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetBestRoute2(IntPtr interfaceLuid, uint interfaceIndex, IntPtr sourceAddress,
        IntPtr destinationAddress, uint addressSortOptions, IntPtr bestRoute, IntPtr bestSourceAddress);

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

        string installRoot = Path.GetFullPath(roots[0]);
        if (!File.Exists(Path.Combine(installRoot, "Antigravity.exe")) && !File.Exists(Path.Combine(installRoot, "Antigravity IDE.exe")))
            return new("INSTALLATION_NOT_FOUND", 0, 0, new Dictionary<string, int>());
        string root = installRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var processIds = new HashSet<int>();
        bool ownershipUnverified = false;
        var candidateNames = new HashSet<string>(["Antigravity", "Antigravity IDE", "language_server", "agy", "webm_encoder"], StringComparer.OrdinalIgnoreCase);
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    string? path = process.MainModule?.FileName;
                    if (path is not null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) processIds.Add(process.Id);
                }
                catch (System.ComponentModel.Win32Exception) { if (candidateNames.Contains(process.ProcessName)) ownershipUnverified = true; }
                catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
            }
        }
        if (processIds.Count == 0)
            return ownershipUnverified
                ? new("PROCESS_OWNER_UNVERIFIED", 0, 0, new Dictionary<string, int>())
                : new("APP_NOT_RUNNING", 0, 0, new Dictionary<string, int>());

        List<TcpRow> rows;
        try
        {
            rows = GetEstablishedRows()
                .Where(row => processIds.Contains(row.ProcessId) && row.RemotePort is 80 or 443 && IsPublicUnicast(row.RemoteAddress))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        { return new("ROUTE_TABLE_UNAVAILABLE", processIds.Count, 0, new Dictionary<string, int>()); }
        if (rows.Count == 0)
            return ownershipUnverified
                ? new("PROCESS_OWNER_UNVERIFIED", processIds.Count, 0, new Dictionary<string, int>())
                : new("NO_ACTIVE_WEB", processIds.Count, 0, new Dictionary<string, int>());

        var byInterface = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int routed = 0;
        foreach (TcpRow row in rows)
        {
            string? alias = ResolveRouteInterfaceName(row.LocalAddress, row.RemoteAddress);
            if (alias is null) continue;
            byInterface[alias] = byInterface.GetValueOrDefault(alias) + 1;
            routed++;
        }
        string code = routed == rows.Count && !ownershipUnverified ? "PROCESS_ROUTE_VERIFIED" : "PROCESS_ROUTE_PARTIAL";
        return new(code, processIds.Count, routed, byInterface);
    }

    public static string? ResolveRouteInterfaceName(IPAddress localAddress, IPAddress remoteAddress)
    {
        if (!TryGetSourceBoundRouteInterfaceIndex(localAddress, remoteAddress, out uint index)) return null;
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                IPInterfaceProperties properties = adapter.GetIPProperties();
                int? adapterIndex = remoteAddress.AddressFamily == AddressFamily.InterNetwork
                    ? properties.GetIPv4Properties()?.Index
                    : properties.GetIPv6Properties()?.Index;
                if (adapterIndex == index) return adapter.Name;
            }
            catch (NetworkInformationException) { }
        }
        return $"ifIndex {index}";
    }

    public static uint? ResolveRouteInterfaceIndex(IPAddress localAddress, IPAddress remoteAddress) =>
        TryGetSourceBoundRouteInterfaceIndex(localAddress, remoteAddress, out uint index) ? index : null;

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
        byte[] localAddress = row.Slice(4, 4).ToArray();
        byte[] address = row.Slice(12, 4).ToArray();
        ushort port = BinaryPrimitives.ReadUInt16BigEndian(row.Slice(16, 2));
        int processId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(20, 4)));
        parsed = new TcpRow(processId, new IPAddress(localAddress), new IPAddress(address), port);
        return true;
    }

    internal static bool TryParseTcp6Row(ReadOnlySpan<byte> row, out TcpRow? parsed)
    {
        parsed = null;
        if (row.Length < 56 || BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(48, 4)) != TcpStateEstablished) return false;
        byte[] localAddress = row.Slice(0, 16).ToArray();
        uint localScopeId = BinaryPrimitives.ReadUInt32BigEndian(row.Slice(16, 4));
        byte[] address = row.Slice(24, 16).ToArray();
        long scopeId = BinaryPrimitives.ReadUInt32BigEndian(row.Slice(40, 4));
        ushort port = BinaryPrimitives.ReadUInt16BigEndian(row.Slice(44, 2));
        int processId = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(52, 4)));
        parsed = new TcpRow(processId, new IPAddress(localAddress, localScopeId), new IPAddress(address, scopeId), port);
        return true;
    }
    private static IntPtr AllocateTcpTable(int addressFamily, out int size)
    {
        size = 0;
        uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, TcpTableOwnerPidAll, 0);
        if (result != ErrorInsufficientBuffer || size < 4) throw new IOException("Не удалось прочитать таблицу TCP-процессов.");
        return Marshal.AllocHGlobal(size);
    }

    private static bool TryGetSourceBoundRouteInterfaceIndex(IPAddress source, IPAddress destination, out uint interfaceIndex)
    {
        interfaceIndex = 0;
        byte[]? sourceSockaddr = CreateSockaddrInet(source);
        byte[]? destinationSockaddr = CreateSockaddrInet(destination);
        if (sourceSockaddr is null || destinationSockaddr is null || source.AddressFamily != destination.AddressFamily) return false;
        IntPtr nativeSource = Marshal.AllocHGlobal(28);
        IntPtr nativeDestination = Marshal.AllocHGlobal(28);
        IntPtr bestRoute = Marshal.AllocHGlobal(104);
        IntPtr bestSource = Marshal.AllocHGlobal(28);
        try
        {
            Marshal.Copy(sourceSockaddr, 0, nativeSource, 28);
            Marshal.Copy(destinationSockaddr, 0, nativeDestination, 28);
            Marshal.Copy(new byte[104], 0, bestRoute, 104);
            Marshal.Copy(new byte[28], 0, bestSource, 28);
            uint status = GetBestRoute2(IntPtr.Zero, 0, nativeSource, nativeDestination, 0, bestRoute, bestSource);
            if (status == 0) interfaceIndex = unchecked((uint)Marshal.ReadInt32(bestRoute, 8));
            return status == 0 && interfaceIndex > 0;
        }
        finally
        {
            Marshal.FreeHGlobal(nativeSource);
            Marshal.FreeHGlobal(nativeDestination);
            Marshal.FreeHGlobal(bestRoute);
            Marshal.FreeHGlobal(bestSource);
        }
    }

    private static byte[]? CreateSockaddrInet(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        bool ipv4 = address.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4;
        bool ipv6 = address.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16;
        if (!ipv4 && !ipv6) return null;
        byte[] result = new byte[28];
        BinaryPrimitives.WriteUInt16LittleEndian(result, ipv4 ? (ushort)AfInet : (ushort)AfInet6);
        bytes.CopyTo(result, ipv4 ? 4 : 8);
        if (ipv6 && address.ScopeId != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(24), checked((uint)address.ScopeId));
        return result;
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
