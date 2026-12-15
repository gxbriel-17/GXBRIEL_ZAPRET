using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace GxbrielZapret.Services.Platform;

internal static class AntigravityProcesses
{
    private const uint SnapshotProcesses = 0x00000002;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeap;
        public uint ModuleId, Threads, ParentProcessId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    internal static bool BelongsTo(string? executable, IEnumerable<string> componentPaths)
    {
        if (string.IsNullOrWhiteSpace(executable)) return false;
        string full = Path.GetFullPath(executable);
        foreach (string path in componentPaths)
        {
            if (string.Equals(full, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) return true;
            string? install = AntigravityDiscovery.InstallRootFor(path);
            if (install is not null && full.StartsWith(install.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static List<Process> Find(string? root, out List<string> unverified)
    {
        var result = new List<Process>();
        unverified = new List<string>();
        var paths = AntigravityDiscovery.Find(root).Values.ToList();
        string? manualInstall = string.IsNullOrWhiteSpace(root) ? null : AntigravityDiscovery.InstallRootFor(root);
        if (manualInstall is not null)
            paths.AddRange(new[] { "Antigravity.exe", "Antigravity IDE.exe" }.Select(n => Path.Combine(manualInstall, n)).Where(File.Exists));
        var roots = new List<Process>();
        foreach (string name in new[] { "Antigravity", "Antigravity IDE", "language_server", "agy", "webm_encoder" })
            foreach (var process in Process.GetProcessesByName(name))
            {
                if (Belongs(process, paths, out string? error)) roots.Add(process);
                else
                {
                    if (error is not null) unverified.Add($"{process.ProcessName} ({process.Id}) — путь не проверен: {error}; процесс не затронут");
                    process.Dispose();
                }
            }
        var parents = ReadParents();
        var descendants = GetDescendantPids(roots.Select(p => p.Id), parents).ToHashSet();
        descendants.ExceptWith(roots.Select(p => p.Id));
        bool added;
        do
        {
            added = false;
            foreach (var pair in parents)
                if (descendants.Contains(pair.Key) && roots.All(p => p.Id != pair.Key) && roots.Any(p => p.Id == pair.Value))
                {
                    try
                    {
                        var child = Process.GetProcessById(pair.Key);
                        if (Belongs(child, paths, out string? error)) { roots.Add(child); descendants.Add(pair.Key); added = true; }
                        else
                        {
                            if (error is not null) unverified.Add($"PID {pair.Key} — потомок процесса выбранной установки, путь не проверен: {error}; процесс не затронут");
                            child.Dispose();
                        }
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
        } while (added);
        result.AddRange(roots.OrderByDescending(p => Depth(p.Id, parents)));
        return result;
    }

    internal static IReadOnlySet<int> GetDescendantPids(IEnumerable<int> rootPids, IReadOnlyDictionary<int, int> parentByPid)
    {
        var descendants = rootPids.ToHashSet();
        bool added;
        do
        {
            added = false;
            foreach (var pair in parentByPid)
                if (!descendants.Contains(pair.Key) && descendants.Contains(pair.Value))
                    added |= descendants.Add(pair.Key);
        } while (added);
        return descendants;
    }

    private static bool Belongs(Process process, IEnumerable<string> paths, out string? error)
    {
        try { error = null; return BelongsTo(process.MainModule?.FileName, paths); }
        catch (System.ComponentModel.Win32Exception ex) { error = ex.Message; return false; }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { error = ex.Message; return false; }
    }

    private static int Depth(int pid, IReadOnlyDictionary<int, int> parents)
    {
        int depth = 0;
        var seen = new HashSet<int> { pid };
        while (parents.TryGetValue(pid, out int parent) && seen.Add(parent)) { depth++; pid = parent; }
        return depth;
    }

    private static Dictionary<int, int> ReadParents()
    {
        var result = new Dictionary<int, int>();
        IntPtr snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return result;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            if (Process32First(snapshot, ref entry)) do { result[(int)entry.ProcessId] = (int)entry.ParentProcessId; } while (Process32Next(snapshot, ref entry));
        }
        finally { CloseHandle(snapshot); }
        return result;
    }

    internal static IReadOnlyList<string> Describe(string? root)
    {
        var result = new List<string>();
        var processes = Find(root, out var unverified);
        foreach (var process in processes)
            using (process)
                try { result.Add(process.ProcessName + " (" + process.Id + ")"); } catch (InvalidOperationException) { }
        result.AddRange(unverified);
        return result;
    }

    internal static Task<IReadOnlyList<string>> RequestCloseAsync(string? root, CancellationToken ct)
        => CloseAsync(root, false, ct);

    internal static Task<IReadOnlyList<string>> TerminateAsync(string? root, CancellationToken ct)
        => CloseAsync(root, true, ct);

    private static async Task<IReadOnlyList<string>> CloseAsync(string? root, bool force, CancellationToken ct)
    {
        var closeFailures = new List<string>();
        for (int pass = 0; pass < (force ? 3 : 1); pass++)
        {
            var processes = await Task.Run(() => Find(root, out _), ct).ConfigureAwait(false);
            if (processes.Count == 0)
                return (await Task.Run(() => Describe(root), ct).ConfigureAwait(false)).Concat(closeFailures).Distinct().ToArray();
            try
            {
            await Task.Run(() =>
            {
                foreach (var process in processes)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!process.HasExited)
                        {
                            // Descendants are enumerated individually and path-verified against this installation.
                            if (force) process.Kill();
                            else
                            {
                                IntPtr window = process.MainWindowHandle;
                                if (window != IntPtr.Zero && !PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero))
                                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                            }
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        try { if (!process.HasExited) closeFailures.Add($"{process.ProcessName} ({process.Id}) — отказано в завершении: {ex.Message}"); }
                        catch (InvalidOperationException) { }
                    }
                }
            }, ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                foreach (var process in processes)
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            ct.ThrowIfCancellationRequested();
            var remaining = await Task.Run(() => Describe(root), ct).ConfigureAwait(false);
            if (remaining.Count == 0 || !force) return remaining.Concat(closeFailures).Distinct().ToArray();
            await Task.Delay(250, ct).ConfigureAwait(false);
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return (await Task.Run(() => Describe(root), ct).ConfigureAwait(false)).Concat(closeFailures).Distinct().ToArray();
    }
}
