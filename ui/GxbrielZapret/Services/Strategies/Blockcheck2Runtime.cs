using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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

    public static bool IsCachedInstalled() => IsCachedInstalledAt(Path.Combine(AppPaths.EngineDir, "blockcheck2"));

    internal static bool IsCachedInstalledAt(string root)
    {
        string marker = Path.Combine(root, "payload.sha256");
        if (!File.Exists(marker) || !Regex.IsMatch(File.ReadAllText(marker).Trim(), "^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)) return false;
        string[] required =
        {
            "blockcheck2.sh", "config.default", "common/base.sh", "blockcheck2.d/standard/10-http-basic.sh",
            "cygwin/bin/bash.exe", "cygwin/bin/cygwin1.dll", "cygwin/bin/curl.exe", "cygwin/bin/gawk.exe",
            "cygwin/bin/grep.exe", "cygwin/bin/sed.exe", "cygwin/usr/local/bin/curl.exe"
        };
        return required.All(path => File.Exists(Path.Combine(root, path)));
    }

    internal static bool NeedsOnDemandDownload(bool hasBundledPayload, bool cached) => !hasBundledPayload && !cached;

    public static Blockcheck2Environment EnsureInstalled(CancellationToken cancellationToken = default, IProgress<string>? progress = null)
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
                if (NeedsOnDemandDownload(hasBundledPayload: false, cached: IsCachedInstalled()))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var keyStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GXBRIEL_ZAPRET.release-public-key.pem")
                        ?? throw new CryptographicException("В приложении отсутствует открытый ключ канала выпуска.");
                    using var keyReader = new StreamReader(keyStream, Encoding.UTF8);
                    var updater = new UpdaterService();
                    IProgress<double>? downloadProgress = progress is null ? null : new Progress<double>(value =>
                    {
                        try { progress.Report($"Загрузка расширенного Blockcheck2: {value:F0}%"); } catch { }
                    });
                    Blockcheck2PackageService.InstallLatestAsync(updater.ReleaseHttp,
                        Blockcheck2PackageService.ReleaseRepository, UpdaterService.AppVersion,
                        keyReader.ReadToEnd(), root, cancellationToken, downloadProgress).GetAwaiter().GetResult();
                }
            }
            else
            {
                string hash = Convert.ToHexString(SHA256.HashData(payload));
                payload.Position = 0;
                using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
                if (!File.Exists(marker) || File.ReadAllText(marker) != hash ||
                    zip.Entries.Any(entry => !File.Exists(Path.Combine(root, entry.FullName)) || new FileInfo(Path.Combine(root, entry.FullName)).Length != entry.Length))
                {
                    Directory.CreateDirectory(root);
                    string prefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
                    foreach (var entry in zip.Entries)
                    {
                        string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Некорректный путь в окружении blockcheck2.");
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        entry.ExtractToFile(target, overwrite: true);
                    }
                    File.WriteAllText(marker, hash);
                }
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

    /// <summary>
    /// Installs the on-demand blockcheck2 feature pack from a locally downloaded archive after
    /// verifying its SHA-256 hash, protecting against zip-slip and rolling back on failure (#4).
    /// </summary>
    public static void InstallFromVerifiedArchive(string archivePath, string expectedSha256, string? targetRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            throw new FileNotFoundException("Архив пакета blockcheck2 не найден.", archivePath);
        if (string.IsNullOrWhiteSpace(expectedSha256))
            throw new ArgumentException("Ожидаемый SHA-256 пакета не задан.", nameof(expectedSha256));

        string actualHash;
        using (var stream = File.OpenRead(archivePath))
            actualHash = Convert.ToHexString(SHA256.HashData(stream));

        if (!string.Equals(actualHash, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма пакета blockcheck2 не совпадает с доверенным манифестом.");

        string root = targetRootOverride ?? Path.Combine(AppPaths.EngineDir, "blockcheck2");
        string staging = root + ".staging-" + Guid.NewGuid().ToString("N");
        string backup = root + ".bak-" + Guid.NewGuid().ToString("N");
        bool movedBackup = false;

        try
        {
            Directory.CreateDirectory(staging);
            string prefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                foreach (var entry in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                    if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Обнаружен небезопасный путь в архиве blockcheck2.");
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                }
            }
            File.WriteAllText(Path.Combine(staging, "payload.sha256"), actualHash);

            if (Directory.Exists(root))
            {
                Directory.Move(root, backup);
                movedBackup = true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(root)!);
            Directory.Move(staging, root);

            if (movedBackup && Directory.Exists(backup))
                try { Directory.Delete(backup, recursive: true); } catch { }
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
            if (movedBackup && !Directory.Exists(root) && Directory.Exists(backup))
                try { Directory.Move(backup, root); } catch { }
            throw;
        }
    }
}
