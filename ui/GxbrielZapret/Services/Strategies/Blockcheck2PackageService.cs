using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GxbrielZapret.Services.Infrastructure;

namespace GxbrielZapret.Services.Strategies;

public sealed record Blockcheck2PackageManifest(string Version, string FileName, string Url, string Sha256, long Size);

/// <summary>Fetches a version-pinned Blockcheck2 feature pack only when the user requests that feature.</summary>
public static class Blockcheck2PackageService
{
    public const string ManifestFileName = "blockcheck2-package.json";
    public const string SignatureFileName = "blockcheck2-package.sig";
    public const string ArchiveFileName = "blockcheck2-runtime.zip";
    private const int ManifestLimit = 32 * 1024;
    private const int SignatureLimit = 1024;
    private const int ReleaseMetadataLimit = 1024 * 1024;
    private const long PackageLimit = 96L * 1024 * 1024;

    public static string ReleaseRepository => typeof(Blockcheck2PackageService).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "GxbrielZapret.ReleaseRepository")?.Value
        ?? AppUpdateService.Repository;

    internal static Uri AssetUri(string repository, string tag, string fileName) =>
        new($"https://github.com/{repository}/releases/download/{tag}/{fileName}");

    internal static Blockcheck2PackageManifest VerifyManifest(byte[] bytes, byte[] signature, string publicKey, string repository, string version)
    {
        if (bytes.Length is 0 or > ManifestLimit || signature.Length is 0 or > SignatureLimit)
            throw new InvalidDataException("Манифест пакета Blockcheck2 имеет недопустимый размер.");

        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKey);
        if (!rsa.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Подпись пакета Blockcheck2 не подтверждена. Загрузка отменена.");

        var manifest = JsonSerializer.Deserialize<Blockcheck2PackageManifest>(bytes)
            ?? throw new InvalidDataException("Пустой манифест пакета Blockcheck2.");
        string tag = "v" + version;
        if (manifest.Version != version || manifest.FileName != ArchiveFileName ||
            !Regex.IsMatch(manifest.Sha256 ?? "", "^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant) ||
            manifest.Size is < 1 or > PackageLimit ||
            manifest.Url != AssetUri(repository, tag, ArchiveFileName).AbsoluteUri)
            throw new InvalidDataException("Манифест пакета Blockcheck2 не соответствует версии приложения.");
        return manifest;
    }

    internal static async Task InstallLatestAsync(HttpClient http, string repository, string version, string publicKey,
        string targetRoot, CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        if (!Regex.IsMatch(repository, "^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Канал загрузки Blockcheck2 не настроен.");

        string tag = "v" + version;
        using (var releaseResponse = await http.GetAsync(
                   $"https://api.github.com/repos/{repository}/releases/tags/{Uri.EscapeDataString(tag)}",
                   HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            if (releaseResponse.StatusCode == HttpStatusCode.NotFound)
                throw new FileNotFoundException($"Для версии GX {version} нет опубликованного пакета Blockcheck2. Обновите GX и повторите попытку.");
            releaseResponse.EnsureSuccessStatusCode();
            using var release = JsonDocument.Parse(await ReadBoundedAsync(releaseResponse.Content, ReleaseMetadataLimit, cancellationToken).ConfigureAwait(false));
            var root = release.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagElement) || tagElement.GetString() != tag ||
                root.TryGetProperty("draft", out var draft) && draft.GetBoolean() ||
                root.TryGetProperty("prerelease", out var prerelease) && prerelease.GetBoolean())
                throw new InvalidDataException("Пакет Blockcheck2 отсутствует в официальном выпуске этой версии GX.");
        }

        byte[] manifestBytes = await GetSmallAsync(http, AssetUri(repository, tag, ManifestFileName), ManifestLimit, cancellationToken).ConfigureAwait(false);
        byte[] signature = await GetSmallAsync(http, AssetUri(repository, tag, SignatureFileName), SignatureLimit, cancellationToken).ConfigureAwait(false);
        var manifest = VerifyManifest(manifestBytes, signature, publicKey, repository, version);

        string temporaryRoot = Path.Combine(Path.GetTempPath(), "GXBRIEL_ZAPRET-blockcheck2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryRoot);
        string archive = Path.Combine(temporaryRoot, ArchiveFileName);
        try
        {
            await DownloadArchiveAsync(http, new Uri(manifest.Url), archive, manifest.Size, cancellationToken, progress).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Blockcheck2Runtime.InstallFromVerifiedArchive(archive, manifest.Sha256, targetRoot);
        }
        finally
        {
            try { if (Directory.Exists(temporaryRoot)) Directory.Delete(temporaryRoot, recursive: true); } catch { }
        }
    }

    private static async Task<byte[]> GetSmallAsync(HttpClient http, Uri uri, int maximumBytes, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await ReadBoundedAsync(response.Content, maximumBytes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        await using var input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[4096];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > maximumBytes) throw new InvalidDataException("Ответ канала Blockcheck2 слишком большой.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static async Task DownloadArchiveAsync(HttpClient http, Uri uri, string path, long expectedSize,
        CancellationToken cancellationToken, IProgress<double>? progress)
    {
        if (expectedSize is < 1 or > PackageLimit) throw new InvalidDataException("Размер пакета Blockcheck2 выходит за допустимые пределы.");
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true);
        byte[] buffer = new byte[131072];
        int read;
        long total = 0;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > expectedSize || total > PackageLimit) throw new InvalidDataException("Сервер прислал больше данных, чем указано в подписанном манифесте Blockcheck2.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            try { progress?.Report((double)total / expectedSize * 100); } catch { }
        }
        if (total != expectedSize) throw new InvalidDataException("Загрузка Blockcheck2 прервалась: размер не совпадает с подписанным манифестом.");
    }
}
