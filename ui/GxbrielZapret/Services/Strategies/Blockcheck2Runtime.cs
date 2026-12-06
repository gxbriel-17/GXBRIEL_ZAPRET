using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Infrastructure;

namespace GxbrielZapret.Services.Strategies;

public sealed record Blockcheck2Environment(string Root, string Bash, string Script, string Curl, string Winws, string Mdig);

public static class Blockcheck2Runtime
{
    private static readonly object InstallLock = new();
    private const string EmbeddedResourceName = "GXBRIEL_ZAPRET.engine.blockcheck2-runtime.zip";

    public static bool HasBundledPayload() =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(EmbeddedResourceName) is not null;

    public static bool IsCachedInstalled()
    {
        string root = Path.Combine(AppPaths.EngineDir, "blockcheck2");
        string marker = Path.Combine(root, "payload.sha256");
        string bash = Path.Combine(root, "cygwin", "bin", "bash.exe");
        string script = Path.Combine(root, "blockcheck2.sh");
        return File.Exists(marker) && !string.IsNullOrWhiteSpace(File.ReadAllText(marker)) &&
               File.Exists(bash) && File.Exists(script);
    }

    public static Blockcheck2Environment EnsureInstalled()
    {
        lock (InstallLock)
        {
            if (!File.Exists(AppPaths.WinwsExe) && !AppPaths.TryRestoreBundledEngine(out string? error))
                throw new IOException(error ?? "Не удалось подготовить движок blockcheck2.");
            EngineValidator.EnsureEngineVerified();
            string root = Path.Combine(AppPaths.EngineDir, "blockcheck2");
            string marker = Path.Combine(root, "payload.sha256");
            string bash = Path.Combine(root, "cygwin", "bin", "bash.exe");
            using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResourceName);
            if (payload is null)
            {
                if (!IsCachedInstalled())
                    throw new FileNotFoundException("Расширенный пакет blockcheck2 отсутствует в облегчённой сборке и не кэширован на диске.");
            }
            else
            {
                InstallFromZipStream(payload, root, expectedSha256: null);
            }

            // All Cygwin executables share one DLL and process table so upstream kill/wait works.
            string bin = Path.GetDirectoryName(bash)!;
            foreach (string name in new[] { "winws2.exe", "mdig.exe", "WinDivert.dll", "WinDivert64.sys" })
                CopyIfChanged(Path.Combine(AppPaths.EngineDir, name), Path.Combine(bin, name));
            if (!File.Exists(Path.Combine(bin, "cygwin1.dll"))) CopyIfChanged(Path.Combine(AppPaths.EngineDir, "cygwin1.dll"), Path.Combine(bin, "cygwin1.dll"));
            foreach (string source in Directory.EnumerateFiles(AppPaths.LuaDir, "*", SearchOption.AllDirectories))
                CopyIfChanged(source, Path.Combine(root, "lua", Path.GetRelativePath(AppPaths.LuaDir, source)));
            Directory.CreateDirectory(Path.Combine(root, "cygwin", "tmp"));
            Directory.CreateDirectory(Path.Combine(root, "cygwin", "home", "gxbriel"));
            string binCurl = Path.Combine(bin, "curl.exe");
            string legacyLocalCurl = Path.Combine(root, "cygwin", "usr", "local", "bin", "curl.exe");
            string resolvedCurl = File.Exists(binCurl) ? binCurl : legacyLocalCurl;
            return new(root, bash, Path.Combine(root, "blockcheck2.sh"),
                resolvedCurl,
                Path.Combine(bin, "winws2.exe"), Path.Combine(bin, "mdig.exe"));
        }
    }

    internal static void InstallFromZipStream(Stream payload, string root, string? expectedSha256)
    {
        if (!payload.CanSeek)
        {
            using var buffered = new MemoryStream();
            payload.CopyTo(buffered);
            buffered.Position = 0;
            InstallFromZipStream(buffered, root, expectedSha256);
            return;
        }

        payload.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(payload));
        if (!string.IsNullOrWhiteSpace(expectedSha256) &&
            !string.Equals(hash, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Контрольная сумма пакета blockcheck2 не совпадает (ожидалось {expectedSha256}, получено {hash}).");
        }

        payload.Position = 0;
        string marker = Path.Combine(root, "payload.sha256");
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read, leaveOpen: true);
        if (File.Exists(marker) && File.ReadAllText(marker) == hash &&
            zip.Entries.All(entry => File.Exists(Path.Combine(root, entry.FullName)) && new FileInfo(Path.Combine(root, entry.FullName)).Length == entry.Length))
        {
            return;
        }

        string staging = root + ".staging-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Directory.CreateDirectory(staging);
            string stagingPrefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                string target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                if (!target.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Некорректный путь в окружении blockcheck2.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
            File.WriteAllText(Path.Combine(staging, "payload.sha256"), hash);

            Directory.CreateDirectory(root);
            string rootPrefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
            foreach (string stagedFile in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(staging, stagedFile);
                string dest = Path.GetFullPath(Path.Combine(root, rel));
                if (!dest.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Некорректный путь назначения blockcheck2.");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(stagedFile, dest, overwrite: true);
            }
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    private static void CopyIfChanged(string source, string target)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("Не найден файл окружения blockcheck2.", source);
        if (File.Exists(target))
        {
            using var original = File.OpenRead(source);
            using var installed = File.OpenRead(target);
            if (SHA256.HashData(original).AsSpan().SequenceEqual(SHA256.HashData(installed))) return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
    }
}
