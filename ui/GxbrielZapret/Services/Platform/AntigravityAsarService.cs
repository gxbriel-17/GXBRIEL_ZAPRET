using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GxbrielZapret.Services.Platform;

/// <summary>Read-only inventory and integrity inspection for Electron ASAR archives.</summary>
public sealed record AntigravityAsarInspection(
    string Path,
    long Length,
    string Sha256,
    string HeaderJsonSha256,
    string? PackageVersion,
    int FileCount,
    int UnpackedFileCount,
    int IntegrityMetadataCount,
    int IntegrityVerifiedCount,
    int IntegrityFailureCount,
    int IntegritySkippedCount,
    bool HasRootIntegrityMetadata,
    string EmbeddedIntegrityFuse,
    string OnlyLoadAppFromAsarFuse,
    string Summary)
{
    public string DisplaySummary =>
        $"ASAR v{PackageVersion ?? "?"}: целостность {IntegrityVerifiedCount}/{FileCount}, ошибок {IntegrityFailureCount}, пропусков {IntegritySkippedCount}. " +
        $"Electron fuses: embedded integrity — {EmbeddedIntegrityFuse}, only-ASAR — {OnlyLoadAppFromAsarFuse}.";

    public bool AllFileIntegrityVerified => FileCount > 0 &&
        IntegrityMetadataCount == FileCount && IntegrityVerifiedCount == FileCount &&
        IntegrityFailureCount == 0 && IntegritySkippedCount == 0;
}

public static class AntigravityAsarService
{
    private const int MaxHeaderBytes = 64 * 1024 * 1024;
    private const int MaxFileCount = 200_000;
    private const int MaxDirectoryDepth = 128;
    private const long MaxTotalIntegrityBytes = 1024L * 1024 * 1024;

    private sealed record Entry(string Path, long Size, long Offset, bool Unpacked, JsonElement Integrity, bool HasIntegrity);

    public static AntigravityAsarInspection Inspect(string archivePath, string? electronExecutable = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        string fullPath = Path.GetFullPath(archivePath);
        using var archive = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (archive.Length < 16) throw new InvalidDataException("ASAR заголовок обрезан.");

        Span<byte> prefix = stackalloc byte[8];
        archive.ReadExactly(prefix);
        uint headerPickleMarker = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
        uint headerPickleSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
        if (headerPickleMarker != 4 || headerPickleSize is < 8 or > MaxHeaderBytes || headerPickleSize > archive.Length - 8)
            throw new InvalidDataException("Размер ASAR заголовка некорректен.");

        byte[] pickle = new byte[checked((int)headerPickleSize)];
        archive.ReadExactly(pickle);
        uint payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(pickle);
        uint jsonSize = BinaryPrimitives.ReadUInt32LittleEndian(pickle.AsSpan(4));
        if (payloadSize != headerPickleSize - 4 || jsonSize > payloadSize - 4 || jsonSize > int.MaxValue)
            throw new InvalidDataException("ASAR pickle заголовка некорректен.");
        ReadOnlySpan<byte> jsonBytes = pickle.AsSpan(8, (int)jsonSize);
        using JsonDocument document = JsonDocument.Parse(jsonBytes.ToArray(),
            new JsonDocumentOptions { MaxDepth = MaxDirectoryDepth * 4 });
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("В ASAR отсутствует корневой каталог files.");

        long dataOffset = checked(8L + headerPickleSize);
        var entries = new List<Entry>();
        ReadDirectory(files, "", entries, MaxFileCount, 0);
        string unpackedRoot = fullPath + ".unpacked";
        int unpackedCount = 0, metadataCount = 0, verifiedCount = 0, failures = 0, skipped = 0;
        long bytesToVerify = 0;

        foreach (Entry entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Unpacked) unpackedCount++;
            if (!entry.HasIntegrity) { skipped++; continue; }
            metadataCount++;
            bytesToVerify = checked(bytesToVerify + entry.Size);
            if (bytesToVerify > MaxTotalIntegrityBytes) { skipped += entries.Count - metadataCount + 1; break; }
            try
            {
                using Stream content = entry.Unpacked
                    ? OpenUnpacked(unpackedRoot, entry.Path)
                    : OpenPackedSlice(archive, dataOffset, archive.Length, entry);
                if (VerifyIntegrity(content, entry.Integrity)) verifiedCount++;
                else failures++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            { failures++; }
        }

        string? packageVersion = TryReadPackageVersion(archive, dataOffset, archive.Length, files, unpackedRoot);
        string archiveSha = HashStream(archive, ct);
        string headerSha = Convert.ToHexString(SHA256.HashData(jsonBytes));
        bool hasArchiveIntegrity = root.TryGetProperty("integrity", out JsonElement archiveIntegrity) &&
            archiveIntegrity.ValueKind == JsonValueKind.Object;
        string embeddedIntegrityFuse = electronExecutable is null ? "Не проверен" : ReadFuseState(electronExecutable, 4);
        string onlyLoadAppFromAsarFuse = electronExecutable is null ? "Не проверен" : ReadFuseState(electronExecutable, 5);
        string summary = $"ASAR {(packageVersion is null ? "версия не найдена" : "v" + packageVersion)}; файлов: {entries.Count}, распакованных: {unpackedCount}; " +
            $"SHA-256 архива: {archiveSha}; файловых integrity-проверок: {verifiedCount}/{entries.Count}, ошибок: {failures}, пропущено: {skipped}. " +
            (hasArchiveIntegrity ? "Дополнительный объект integrity в корне ASAR присутствует." : "Дополнительного объекта integrity в корне ASAR нет.") +
            $" Electron fuses: integrity={embeddedIntegrityFuse}, only-ASAR={onlyLoadAppFromAsarFuse}.";
        return new AntigravityAsarInspection(fullPath, archive.Length, archiveSha, headerSha, packageVersion,
            entries.Count, unpackedCount, metadataCount, verifiedCount, failures, skipped, hasArchiveIntegrity,
            embeddedIntegrityFuse, onlyLoadAppFromAsarFuse, summary);
    }

    private static string ReadFuseState(string executable, int option)
    {
        const string sentinelText = "dL7pKGdnNz796PbbjQWNKmHXBZaB9tsX";
        byte[] sentinel = Encoding.ASCII.GetBytes(sentinelText);
        using var file = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            4 * 1024 * 1024, FileOptions.SequentialScan);
        byte[] buffer = new byte[4 * 1024 * 1024 + sentinel.Length - 1];
        long position = 0;
        long? found = null;
        while (position < file.Length)
        {
            int wanted = (int)Math.Min(buffer.Length, file.Length - position);
            file.Position = position;
            int read = file.Read(buffer, 0, wanted);
            if (read <= 0) break;
            int at = buffer.AsSpan(0, read).IndexOf(sentinel);
            if (at >= 0)
            {
                long markerPosition = position + at;
                if (found.HasValue && found.Value != markerPosition) return "Неоднозначно";
                found = markerPosition;
            }
            if (read <= sentinel.Length - 1) break;
            position += read - (sentinel.Length - 1);
        }
        if (!found.HasValue) return "Маркер отсутствует";
        long wire = found.Value + sentinel.Length;
        if (wire + 2 > file.Length) return "Повреждён";
        file.Position = wire;
        int version = file.ReadByte(), length = file.ReadByte();
        if (version != 1 || length <= option || wire + 2 + length > file.Length) return "Неизвестная версия";
        file.Position = wire + 2 + option;
        return file.ReadByte() switch
        {
            0x30 => "Выключен",
            0x31 => "Включён",
            0x90 => "Наследуется",
            0x72 => "Удалён",
            _ => "Неизвестно"
        };
    }

    private static void ReadDirectory(JsonElement directory, string parent, List<Entry> entries, int maxFiles, int depth)
    {
        if (depth > MaxDirectoryDepth) throw new InvalidDataException("Глубина каталогов ASAR превышает безопасный предел.");
        foreach (JsonProperty property in directory.EnumerateObject())
        {
            string name = property.Name;
            if (name.Length == 0 || name is "." or ".." || name.Contains('/') || name.Contains('\\') || name.Contains(':'))
                throw new InvalidDataException("В ASAR найден небезопасный путь.");
            string relative = parent.Length == 0 ? name : parent + "/" + name;
            JsonElement value = property.Value;
            if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ASAR entry имеет неверный формат.");
            if (value.TryGetProperty("link", out _))
                throw new InvalidDataException("ASAR содержит ссылку; безопасный анализ остановлен.");
            if (value.TryGetProperty("files", out JsonElement children))
            {
                if (children.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ASAR directory имеет неверный формат.");
                ReadDirectory(children, relative, entries, maxFiles, depth + 1);
                continue;
            }
            if (entries.Count >= maxFiles) throw new InvalidDataException("ASAR содержит слишком много файлов.");
            if (!value.TryGetProperty("size", out JsonElement sizeValue) || !sizeValue.TryGetInt64(out long size) || size < 0)
                throw new InvalidDataException("ASAR file size некорректен.");
            bool unpacked = value.TryGetProperty("unpacked", out JsonElement unpackedValue) && unpackedValue.ValueKind == JsonValueKind.True;
            long offset = 0;
            if (!unpacked && (!value.TryGetProperty("offset", out JsonElement offsetValue) ||
                !long.TryParse(offsetValue.GetString(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out offset) || offset < 0))
                throw new InvalidDataException("ASAR file offset некорректен.");
            bool hasIntegrity = value.TryGetProperty("integrity", out JsonElement integrity) && integrity.ValueKind == JsonValueKind.Object;
            entries.Add(new Entry(relative, size, offset, unpacked, hasIntegrity ? integrity : default, hasIntegrity));
        }
    }

    private static Stream OpenPackedSlice(FileStream archive, long dataOffset, long archiveLength, Entry entry)
    {
        long start = checked(dataOffset + entry.Offset);
        if (start > archiveLength || entry.Size > archiveLength - start) throw new InvalidDataException("ASAR file выходит за границы архива.");
        return new BoundedStream(archive, start, entry.Size);
    }

    private static Stream OpenUnpacked(string unpackedRoot, string relative)
    {
        string root = Path.GetFullPath(unpackedRoot) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(unpackedRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("ASAR unpacked path выходит из каталога.");
        string current = Path.GetFullPath(unpackedRoot);
        foreach (string part in relative.Split('/'))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("ASAR unpacked содержит reparse point.");
        }
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
    }

    private static bool VerifyIntegrity(Stream content, JsonElement integrity)
    {
        if (!integrity.TryGetProperty("algorithm", out JsonElement algorithm) || algorithm.GetString() != "SHA256" ||
            !integrity.TryGetProperty("hash", out JsonElement hashValue) || !integrity.TryGetProperty("blockSize", out JsonElement blockValue) ||
            !blockValue.TryGetInt64(out long blockSize) || blockSize is < 1 or > 64 * 1024 * 1024 ||
            !integrity.TryGetProperty("blocks", out JsonElement blocks) || blocks.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("ASAR file integrity metadata некорректны.");
        if (content.CanSeek) content.Position = 0;
        using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        int blockIndex = 0;
        long remaining = content.CanSeek ? content.Length : -1;
        if (remaining == 0)
        {
            bool blocksValid = blocks.GetArrayLength() == 0 ||
                blocks.GetArrayLength() == 1 && FixedHexEquals(SHA256.HashData([]), blocks[0].GetString());
            bool valid = blocksValid && FixedHexEquals(SHA256.HashData([]), hashValue.GetString());
            if (content.CanSeek) content.Position = 0;
            return valid;
        }
        while (remaining != 0)
        {
            using var blockHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long blockRemaining = remaining < 0 ? blockSize : Math.Min(blockSize, remaining);
            while (blockRemaining > 0)
            {
                int read = content.Read(buffer, 0, (int)Math.Min(buffer.Length, blockRemaining));
                if (read == 0) throw new InvalidDataException("ASAR file обрезан.");
                whole.AppendData(buffer, 0, read); blockHash.AppendData(buffer, 0, read);
                blockRemaining -= read;
                if (remaining > 0) remaining -= read;
            }
            if (blocks.GetArrayLength() <= blockIndex || !FixedHexEquals(blockHash.GetHashAndReset(), blocks[blockIndex].GetString())) return false;
            blockIndex++;
            if (remaining < 0 && blockRemaining == 0 && content.ReadByte() == -1) break;
        }
        if (blockIndex != blocks.GetArrayLength() || !FixedHexEquals(whole.GetHashAndReset(), hashValue.GetString())) return false;
        if (content.CanSeek) content.Position = 0;
        return true;
    }

    private static string? TryReadPackageVersion(FileStream archive, long dataOffset, long archiveLength, JsonElement files, string unpackedRoot)
    {
        if (!files.TryGetProperty("package.json", out JsonElement package)) return null;
        var entries = new List<Entry>();
        ReadDirectory(files, "", entries, MaxFileCount, 0);
        Entry? entry = entries.FirstOrDefault(e => e.Path == "package.json");
        if (entry is null || entry.Size is < 1 or > 1024 * 1024) return null;
        using Stream source = entry.Unpacked ? OpenUnpacked(unpackedRoot, entry.Path) : OpenPackedSlice(archive, dataOffset, archiveLength, entry);
        using var reader = new StreamReader(source, new UTF8Encoding(false, true));
        using JsonDocument json = JsonDocument.Parse(reader.ReadToEnd());
        return json.RootElement.TryGetProperty("version", out JsonElement version) && version.ValueKind == JsonValueKind.String
            ? version.GetString() : null;
    }

    private static bool FixedHexEquals(byte[] actual, string? expected)
    {
        if (expected is null || expected.Length != actual.Length * 2) return false;
        try { return CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(expected)); }
        catch (FormatException) { return false; }
    }

    private static string HashStream(FileStream stream, CancellationToken ct)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
        }
        stream.Position = 0;
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed class BoundedStream(FileStream stream, long start, long length) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set { if (value < 0 || value > length) throw new ArgumentOutOfRangeException(nameof(value)); _position = value; } }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Min(buffer.Length, length - _position);
            if (count <= 0) return 0;
            lock (stream)
            {
                stream.Position = start + _position;
                int read = stream.Read(buffer[..count]);
                _position += read;
                return read;
            }
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
