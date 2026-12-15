using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GxbrielZapret.Services.Platform;
using Xunit;
using Xunit.Abstractions;

namespace GxbrielZapret.Tests;

public sealed class AntigravityAsarServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gx-asar-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public AntigravityAsarServiceTests(ITestOutputHelper output) { _output = output; Directory.CreateDirectory(_root); }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void Inspect_ReadsPackageVersionAndVerifiesPackedFileIntegrity()
    {
        string path = WriteFixture();

        AntigravityAsarInspection result = AntigravityAsarService.Inspect(path);
        Assert.Equal("2.40.0", result.PackageVersion);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(2, result.IntegrityMetadataCount);
        Assert.Equal(2, result.IntegrityVerifiedCount);
        Assert.Equal(0, result.IntegrityFailureCount);
        Assert.Equal(0, result.IntegritySkippedCount);
        Assert.True(result.AllFileIntegrityVerified);
        Assert.True(result.HasRootIntegrityMetadata);
        Assert.Equal(64, result.Sha256.Length);
    }

    [Fact]
    public void Inspect_ReportsCorruptPackedEntryWithoutChangingArchive()
    {
        string path = WriteFixture();
        byte[] before = File.ReadAllBytes(path);
        byte[] corrupt = before.ToArray();
        corrupt[^1] ^= 0x20;
        File.WriteAllBytes(path, corrupt);
        string beforeHash = Convert.ToHexString(SHA256.HashData(corrupt));

        AntigravityAsarInspection result = AntigravityAsarService.Inspect(path);

        Assert.Equal(1, result.IntegrityFailureCount);
        Assert.False(result.AllFileIntegrityVerified);
        Assert.Equal(beforeHash, result.Sha256);
        Assert.Equal(corrupt, File.ReadAllBytes(path));
    }

    [Fact]
    public void Inspect_RejectsMalformedPickleHeader()
    {
        string path = Path.Combine(_root, "bad.asar");
        File.WriteAllBytes(path, new byte[32]);
        Assert.Throws<InvalidDataException>(() => AntigravityAsarService.Inspect(path));
    }

    [Fact]
    public void Inspect_RejectsTraversalEntry()
    {
        string path = WriteArchive("{\"files\":{\"..\":{\"size\":0,\"offset\":\"0\"}}}", []);
        Assert.Throws<InvalidDataException>(() => AntigravityAsarService.Inspect(path));
    }

    [Fact]
    public void Inspect_RejectsExcessiveDirectoryDepth()
    {
        string nested = "{\"files\":{\"leaf\":{\"size\":0,\"offset\":\"0\"}}}";
        for (int i = 0; i < 140; i++) nested = "{\"files\":{\"d\":" + nested + "}}";
        string path = WriteArchive("{\"files\":{\"root\":" + nested + "}}", []);

        Assert.Throws<InvalidDataException>(() => AntigravityAsarService.Inspect(path));
    }

    [Fact]
    public void Inspect_InstalledAntigravity240_WhenExplicitlyRequested()
    {
        string? path = Environment.GetEnvironmentVariable("GXBRIEL_ANTIGRAVITY_ASAR");
        if (string.IsNullOrWhiteSpace(path)) return;

        string? executable = Environment.GetEnvironmentVariable("GXBRIEL_ANTIGRAVITY_EXE");
        AntigravityAsarInspection result = AntigravityAsarService.Inspect(path, executable);
        _output.WriteLine($"ASAR_FILES={result.FileCount}; FILE_HASHES={result.IntegrityVerifiedCount}; ROOT_METADATA={result.HasRootIntegrityMetadata}; FUSE4={FuseCode(result.EmbeddedIntegrityFuse)}; FUSE5={FuseCode(result.OnlyLoadAppFromAsarFuse)}");

        Assert.Equal("2.40.0", result.PackageVersion);
        Assert.True(result.FileCount > 0);
        Assert.True(result.Length > 4 * 1024 * 1024);
        Assert.Equal(64, result.Sha256.Length);
        if (!string.IsNullOrWhiteSpace(executable))
        {
            Assert.NotEqual("Не проверен", result.EmbeddedIntegrityFuse);
            Assert.NotEqual("Не проверен", result.OnlyLoadAppFromAsarFuse);
        }
    }

    [Fact]
    public async Task Status_InstalledAntigravity240_ReportsReadOnlyAsarAudit()
    {
        string? path = Environment.GetEnvironmentVariable("GXBRIEL_ANTIGRAVITY_ASAR");
        if (string.IsNullOrWhiteSpace(path)) return;
        string root = Directory.GetParent(Path.GetDirectoryName(path)!)!.FullName;
        string before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

        AntigravityStatusResult result = await AntigravityPatcherService.GetStatusAsync(root: root);

        Assert.Equal("PackedUnsupported", result.Ide.State);
        Assert.NotNull(result.Ide.AsarInspection);
        Assert.Equal("2.40.0", result.Ide.AsarInspection!.PackageVersion);
        Assert.Contains("целостность 1197/1197", result.Ide.Details, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(result.Ide.AsarInspection.Sha256, result.Ide.Details, StringComparison.Ordinal);
        Assert.False(result.Ide.CanPatch);
        Assert.Equal("READ_ONLY_DIAGNOSTIC", result.PatchAggregateState);
        Assert.Equal(before, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
    }

    [Fact]
    public async Task Status_MalformedPackedArchive_ExplainsWhyInspectionFailed()
    {
        string root = Path.Combine(_root, "Antigravity");
        string resources = Path.Combine(root, "resources");
        Directory.CreateDirectory(resources);
        File.WriteAllBytes(Path.Combine(root, "Antigravity.exe"), []);
        File.WriteAllBytes(Path.Combine(resources, "app.asar"), new byte[16]);

        AntigravityStatusResult result = await AntigravityPatcherService.GetStatusAsync(root: root);

        Assert.Equal("PackedUnsupported", result.Ide.State);
        Assert.Null(result.Ide.AsarInspection);
        Assert.Contains("ASAR не удалось безопасно проверить", result.Ide.Details);
        Assert.Contains(result.Logs, line => line.Contains("ASAR не удалось безопасно проверить", StringComparison.Ordinal));
    }

    private string WriteFixture()
    {
        byte[] package = Encoding.UTF8.GetBytes("{\"name\":\"antigravity\",\"version\":\"2.40.0\"}");
        byte[] main = Encoding.UTF8.GetBytes("module.exports = 1;\n");
        string mainOffset = package.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string json = "{\"files\":{\"package.json\":" + FileNode(package) +
            ",\"dist\":{\"files\":{\"main.js\":" + FileNode(main, mainOffset) +
            "}}},\"integrity\":{\"algorithm\":\"SHA256\",\"hash\":\"" + Hex(SHA256.HashData(package.Concat(main).ToArray())) +
            "\",\"blockSize\":4096,\"blocks\":[]}}";
        return WriteArchive(json, package.Concat(main).ToArray());
    }

    private static string FileNode(byte[] bytes, string offset = "0")
    {
        int blockSize = 8;
        var blockHashes = new List<string>();
        for (int i = 0; i < bytes.Length; i += blockSize)
            blockHashes.Add(Hex(SHA256.HashData(bytes.AsSpan(i, Math.Min(blockSize, bytes.Length - i)))));
        var integrity = new { algorithm = "SHA256", hash = Hex(SHA256.HashData(bytes)), blockSize, blocks = blockHashes };
        return JsonSerializer.Serialize(new { size = bytes.Length, offset, integrity });
    }

    private string WriteArchive(string headerJson, byte[] payload)
    {
        byte[] json = Encoding.UTF8.GetBytes(headerJson);
        int paddedJsonLength = (json.Length + 3) & ~3;
        uint headerPickleSize = checked((uint)(8 + paddedJsonLength));
        string path = Path.Combine(_root, "app.asar");
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(word, 4);
        output.Write(word);
        BinaryPrimitives.WriteUInt32LittleEndian(word, headerPickleSize);
        output.Write(word);
        BinaryPrimitives.WriteUInt32LittleEndian(word, headerPickleSize - 4);
        output.Write(word);
        BinaryPrimitives.WriteUInt32LittleEndian(word, checked((uint)json.Length));
        output.Write(word);
        output.Write(json);
        for (int i = json.Length; i < paddedJsonLength; i++) output.WriteByte(0);
        output.Write(payload);
        return path;
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    private static string FuseCode(string value) => value switch
    {
        "Выключен" => "DISABLED", "Включён" => "ENABLED", "Наследуется" => "INHERIT",
        "Удалён" => "REMOVED", "Неизвестно" => "UNKNOWN", "Неизвестная версия" => "VERSION_UNKNOWN",
        "Маркер отсутствует" => "NO_MARKER", "Повреждён" => "CORRUPT", "Неоднозначно" => "AMBIGUOUS",
        _ => "NOT_CHECKED"
    };
}
