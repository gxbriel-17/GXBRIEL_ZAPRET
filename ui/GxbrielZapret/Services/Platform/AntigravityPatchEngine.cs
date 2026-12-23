using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GxbrielZapret.Services.Infrastructure;

namespace GxbrielZapret.Services.Platform;

internal sealed record AntigravityByteChange(long Offset, byte[] Bytes);
internal sealed record AntigravityPatchPlan(string State, string Details, IReadOnlyList<AntigravityByteChange> Changes, byte[]? Text = null, string RuleId = "");
internal sealed record AntigravityBackup(int Version, string Target, string OriginalHash, string PatchedHash, string Component);

public enum AntigravityBackupState
{
    Missing,
    Valid,
    Invalid,
    Unavailable,
    // The target hash matches OriginalHash in the manifest; this classification itself never writes the file.
    Restored
}

internal static class AntigravityPatchEngine
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly TimeSpan OperationLockTimeout = TimeSpan.FromSeconds(5);
    internal static Action<string>? TransactionCheckpointForTests { get; set; }

    private const int PatchChunkSize = 4 * 1024 * 1024;
    private static readonly byte[] FieldFromBytes = Encoding.ASCII.GetBytes("ineligible");
    private static readonly byte[] FieldToBytes = Encoding.ASCII.GetBytes("inexigible");

    public static AntigravityPatchPlan Analyze(Stream stream, string component)
    {
        stream.Position = 0;
        if (component is "Ide" or "VsCode")
        {
            if (stream.Length > 32 * 1024 * 1024) return Unknown("JavaScript превышает безопасный размер 32 МБ.");
            using var output = new MemoryStream();
            stream.CopyTo(output);
            string text = Utf8.GetString(output.ToArray());
            return AnalyzeText(text, component);
        }
        if (component is not ("LanguageServer" or "Agy")) return Unknown("Неизвестный компонент.");
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64) return Unknown("Проверка встроенных схем ограничена x64; архитектура неизвестна для этого анализатора.");
        if (pe.PEHeaders.CorHeader is not null) return Unknown("Компонент является .NET-сборкой; ожидается нативный бинарник Antigravity.");
        if (InspectAlternativePatch(stream) is { } alternative && alternative.Details.Contains("прокси-строки=найдены", StringComparison.Ordinal))
            return alternative;
        return AnalyzeInexigible(stream);
    }

    internal static AntigravityPatchPlan AnalyzeInexigible(Stream stream)
    {
        long saved = stream.Position;
        int overlap = FieldFromBytes.Length - 1;
        byte[] buffer = new byte[PatchChunkSize + overlap];
        int bufOffset = 0, carryFrom = 0, carryTo = 0;
        int totalFrom = 0, totalTo = 0;
        try
        {
            stream.Position = 0;
            while (true)
            {
                int n = stream.Read(buffer, bufOffset, buffer.Length - bufOffset);
                bool eof = n == 0;
                int totalLen = bufOffset + n;
                if (totalLen == 0 && eof) break;

                int fromStart = Math.Max(0, bufOffset - carryFrom);
                (int cFrom, int nextCarryFrom) = CountWithCarry(buffer.AsSpan(fromStart, totalLen - fromStart), FieldFromBytes, overlap, eof);
                totalFrom += cFrom;
                carryFrom = nextCarryFrom;

                int toStart = Math.Max(0, bufOffset - carryTo);
                (int cTo, int nextCarryTo) = CountWithCarry(buffer.AsSpan(toStart, totalLen - toStart), FieldToBytes, overlap, eof);
                totalTo += cTo;
                carryTo = nextCarryTo;

                if (eof) break;
                int keep = Math.Min(totalLen, Math.Max(carryFrom, carryTo));
                if (keep > 0) Buffer.BlockCopy(buffer, totalLen - keep, buffer, 0, keep);
                bufOffset = keep;
            }

            if (totalFrom == 0 && totalTo == 0)
                return Unknown("Поле ineligible/inexigible не найдено в бинарнике; файл не изменён.");
            if (totalFrom > 0 && totalTo == 0)
                return new("Unpatched", $"Найдено {totalFrom} вхождений поля ineligible (готово к патчу inexigible).", [], RuleId: "inexigible-v1");
            if (totalTo > 0 && totalFrom == 0)
                return new("Patched", $"Патч inexigible применён ({totalTo} вхождений).", [], RuleId: "inexigible-v1");
            return new("Partial", $"Частичный патч: осталось {totalFrom} ineligible, уже заменено {totalTo} inexigible.", [], RuleId: "inexigible-v1");
        }
        finally { stream.Position = saved; }
    }

    private static (int Count, int NextCarry) CountWithCarry(ReadOnlySpan<byte> data, ReadOnlySpan<byte> needle, int overlap, bool eof)
    {
        int count = 0, pos = 0;
        while (pos <= data.Length - needle.Length)
        {
            int idx = data[pos..].IndexOf(needle);
            if (idx < 0) break;
            count++;
            pos += idx + needle.Length;
        }
        if (eof) return (count, 0);
        int carryStart = Math.Max(pos, Math.Max(0, data.Length - overlap));
        return (count, data.Length - carryStart);
    }

    private static int StreamReplaceBytes(string sourcePath, string destinationPath, ReadOnlySpan<byte> oldBytes, ReadOnlySpan<byte> newBytes)
    {
        int overlap = oldBytes.Length - 1;
        byte[] buffer = new byte[PatchChunkSize + overlap];
        int carryLen = 0, replaced = 0;
        using var src = File.OpenRead(sourcePath);
        using var dst = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough);
        while (true)
        {
            int n = src.Read(buffer, carryLen, buffer.Length - carryLen);
            bool eof = n == 0;
            int totalLen = carryLen + n;
            if (totalLen == 0 && eof) break;

            var data = buffer.AsSpan(0, totalLen);
            int pos = 0;
            while (pos <= data.Length - oldBytes.Length)
            {
                int idx = data[pos..].IndexOf(oldBytes);
                if (idx < 0) break;
                int m = pos + idx;
                if (m > pos) dst.Write(data[pos..m]);
                dst.Write(newBytes);
                replaced++;
                pos = m + oldBytes.Length;
            }

            if (eof)
            {
                if (pos < data.Length) dst.Write(data[pos..]);
                break;
            }

            int carryStart = Math.Max(pos, Math.Max(0, data.Length - overlap));
            if (carryStart > pos) dst.Write(data[pos..carryStart]);
            carryLen = data.Length - carryStart;
            if (carryLen > 0) Buffer.BlockCopy(buffer, carryStart, buffer, 0, carryLen);
        }
        dst.Flush(flushToDisk: true);
        return replaced;
    }

    internal static AntigravityPatchPlan AnalyzeNativeSchemas(string component, AntigravityPatchPlan? region, AntigravityPatchPlan? codeAssist)
    {
        bool legacySchema = region?.State == "LegacyModified" || codeAssist?.State == "LegacyModified";
        if (legacySchema)
            return new("LegacyModified", "Обнаружена схема ответа, изменённая прежним патчером. Доступ и ответ модели не подтверждены; запись отключена.", []);
        if (region?.State == "Unknown" || codeAssist?.State == "Unknown")
            return Unknown("Структура компонента неоднозначна или повреждена; доступна только диагностика и официальный ремонт.");
        if (component == "Agy" && (region is null || codeAssist is null))
            return Unknown("Для CLI нужны обе согласованные схемы AuthResult и LoadCodeAssistResponse; запись отключена.");
        if (component == "LanguageServer" && region is not null)
            return new("Unpatched", "Структура AuthResult распознана только для диагностики. Запись в Language Server отключена.", [], RuleId: "eligibility-read-only-v1");
        if (component == "Agy" && region is not null && codeAssist is not null)
            return new("Unpatched", "Структуры AuthResult и LoadCodeAssistResponse распознаны только для диагностики. Запись в CLI отключена.", [], RuleId: "eligibility-read-only-v1");
        return Unknown("Native-компонент не поддерживается для изменения. Запись отключена; используйте официальный установщик для ремонта.");
    }

    internal static AntigravityPatchPlan? InspectAlternativePatch(Stream stream)
    {
        long saved = stream.Position;
        bool region = false, proxy = false, stockRegion = false, stockProxy = false;
        try
        {
            stream.Position = 0;
            byte[] buffer = new byte[65536 + 32];
            for (long offset = 0; offset < stream.Length; offset += 65536)
            {
                stream.Position = offset;
                int count = (int)Math.Min(buffer.Length, stream.Length - offset);
                stream.ReadExactly(buffer.AsSpan(0, count));
                string text = Encoding.Latin1.GetString(buffer, 0, count);
                region |= text.Contains("inexigible", StringComparison.Ordinal);
                proxy |= text.Contains("AG_LS_PROXY", StringComparison.Ordinal);
                stockRegion |= text.Contains("ineligible", StringComparison.Ordinal);
                stockProxy |= text.Contains("https_proxy", StringComparison.Ordinal);
            }
            if (!region && !proxy) return null;
            // Agy Unlock patches the local binary separately from its runtime proxy
            // launcher. AG_LS_PROXY is NOT required to exist inside the binary for
            // the file patch to be complete. Connection health is a separate check.
            bool complete = region && !stockRegion;
            return new(complete ? "ExternalPatch" : "ExternalPartial",
                $"Маркеры стороннего изменения файла: eligibility={(region ? (stockRegion ? "смешанное состояние" : "изменено") : "не подтверждено")}; " +
                $"прокси-строки={(proxy ? "найдены" : "отсутствуют")}, исходный https_proxy={(stockProxy ? "найден" : "не найден")}. " +
                "Внешний патч и сетевой маршрут проверяются независимо. GX не накладывает изменение поверх стороннего; ответ модели не проверен.", []);
        }
        finally { stream.Position = saved; }
    }

    internal static AntigravityPatchPlan AnalyzeText(string text, string component)
    {
        if (component == "Ide")
        {
            bool legacy = text.Contains("resetIsTierGCPTos(),true", StringComparison.Ordinal);
            if (legacy) return new("LegacyModified", "Обнаружена прежняя подмена признака Google Internal. Доступ и ответ модели не проверены.", []);
            if (text.Contains("resetIsTierGCPTos(),this.", StringComparison.Ordinal) && text.Contains(".isGoogleInternal", StringComparison.Ordinal))
                return new("Unpatched", "Штатная проверка IDE распознана только для диагностики. Запись отключена.", [], RuleId: "eligibility-read-only-v1");
            return Unknown("IDE main.js поддерживается только для чтения; несовместимая версия или сигнатура не изменяется.");
        }
        if (component == "VsCode" && AntigravityHubInstaller.Analyze(text) is { } hub) return hub;
        return Unknown("Для этого компонента нет проверенного правила изменения. Доступны диагностика и проверенное восстановление.");
    }

    private static AntigravityPatchPlan Unknown(string reason) => new("Unknown", reason, []);
    internal static string Hash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
    private static string Store(string path) => Path.Combine(AppPaths.AppDataRoot, "antigravity", "backups",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))));

    private static void WriteBytesDurably(string path, byte[] contents)
    {
        using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            64 * 1024, FileOptions.WriteThrough);
        destination.Write(contents);
        destination.Flush(flushToDisk: true);
    }

    private static void CopyFileDurably(string source, string destinationPath)
    {
        using var input = File.OpenRead(source);
        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            64 * 1024, FileOptions.WriteThrough);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    private static void RemoveTransactionTemps(string directory, string pattern)
    {
        if (!Directory.Exists(directory)) return;
        foreach (string temporary in Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly))
            File.Delete(temporary);
    }

    private static void CleanupTransactionTemps(string target)
    {
        string targetDirectory = Path.GetDirectoryName(target)!;
        RemoveTransactionTemps(targetDirectory, Path.GetFileName(target) + ".gx-*.tmp");

        string store = Store(target);
        RemoveTransactionTemps(store, "current.json.*.tmp");
        RemoveTransactionTemps(store, "*.bin.*.tmp");
    }

    private static void EnsureBackup(string target, string backup, string expectedHash)
    {
        if (File.Exists(backup) && Hash(backup) == expectedHash) return;

        RemoveTransactionTemps(Path.GetDirectoryName(backup)!, Path.GetFileName(backup) + ".*.tmp");
        string temporary = backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            CopyFileDurably(target, temporary);
            if (Hash(temporary) != expectedHash || Hash(target) != expectedHash)
                throw new IOException("Резервная копия не совпадает с неизменённым исходным файлом.");

            // A crash while copying leaves only a temporary file. The content-addressed
            // backup becomes visible only after the full hash is durable and verified.
            File.Move(temporary, backup, overwrite: true);
            if (Hash(backup) != expectedHash)
                throw new IOException("Контрольная сумма установленной резервной копии не совпала.");
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static string GetOperationLockPath(string path) =>
        Path.Combine(Store(Path.GetFullPath(path)), "operation.lock");

    internal static FileStream AcquireOperationLock(string path, CancellationToken ct)
    {
        string lockPath = GetOperationLockPath(path);
        string directory = Path.GetDirectoryName(lockPath)!;
        Directory.CreateDirectory(directory);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
            {
                if (elapsed.Elapsed >= OperationLockTimeout)
                    throw new IOException("Другой экземпляр GXBRIEL изменяет этот компонент. Повторите операцию позже.", ex);
                Thread.Sleep(25);
            }
        }
    }

    internal static bool CanRestore(string path, string component)
    {
        return GetBackupState(path, component) == AntigravityBackupState.Valid;
    }

    internal static AntigravityBackupState GetBackupState(string path, string component) =>
        InspectBackup(path, component, out _);

    internal static AntigravityBackupState InspectBackup(string path, string component, out bool targetMatchesOriginal)
    {
        targetMatchesOriginal = false;
        try
        {
            string manifest = Path.Combine(Store(path), "current.json");
            FileAttributes manifestAttributes;
            try { manifestAttributes = File.GetAttributes(manifest); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { return AntigravityBackupState.Missing; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return AntigravityBackupState.Unavailable; }
            if ((manifestAttributes & FileAttributes.Directory) != 0) return AntigravityBackupState.Invalid;

            var manifestFile = new FileInfo(manifest);
            if (manifestFile.Length > 8192) return AntigravityBackupState.Invalid;
            var saved = JsonSerializer.Deserialize<AntigravityBackup>(File.ReadAllText(manifest));
            if (saved is not { Version: 1 } || saved.Component != component ||
                !string.Equals(saved.Target, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(saved.OriginalHash ?? "", "^[A-F0-9]{64}$") ||
                !Regex.IsMatch(saved.PatchedHash ?? "", "^[A-F0-9]{64}$"))
                return AntigravityBackupState.Invalid;

            string targetHash = Hash(path);
            targetMatchesOriginal = targetHash == saved.OriginalHash;
            if (!targetMatchesOriginal && targetHash != saved.PatchedHash) return AntigravityBackupState.Invalid;

            string backup = Path.Combine(Path.GetDirectoryName(manifest)!, saved.OriginalHash + ".bin");
            FileAttributes backupAttributes;
            try { backupAttributes = File.GetAttributes(backup); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { return AntigravityBackupState.Invalid; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return AntigravityBackupState.Unavailable; }
            if ((backupAttributes & FileAttributes.Directory) != 0) return AntigravityBackupState.Invalid;
            if (Hash(backup) != saved.OriginalHash) return AntigravityBackupState.Invalid;
            return targetMatchesOriginal ? AntigravityBackupState.Restored : AntigravityBackupState.Valid;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        { return AntigravityBackupState.Unavailable; }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException)
        { return AntigravityBackupState.Invalid; }
    }

    private static AntigravityBackup? ReadBackup(string path, string component)
    {
        try
        {
            string dir = Store(path), manifest = Path.Combine(dir, "current.json");
            if (!File.Exists(manifest) || new FileInfo(manifest).Length > 8192) return null;
            var saved = JsonSerializer.Deserialize<AntigravityBackup>(File.ReadAllText(manifest));
            if (saved is not { Version: 1 } || saved.Component != component || !string.Equals(saved.Target, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(saved.OriginalHash ?? "", "^[A-F0-9]{64}$") || saved.PatchedHash != Hash(path)) return null;
            string backup = Path.Combine(dir, saved.OriginalHash + ".bin");
            return File.Exists(backup) && Hash(backup) == saved.OriginalHash ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    internal static void Apply(string path, string component, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        if (component is not ("VsCode" or "LanguageServer" or "Agy"))
            throw new InvalidOperationException("Изменение IDE main.js отключено; доступны диагностика и безопасное восстановление.");
        using var operationLock = AcquireOperationLock(path, ct);
        RejectLink(path);
        CleanupTransactionTemps(path);
        string originalHash = Hash(path);
        AntigravityPatchPlan plan;
        using (var source = File.OpenRead(path)) plan = Analyze(source, component);
        if (component == "VsCode")
        {
            if (plan.RuleId != "hub-installer-1.11-v1" || plan.State is not ("Unpatched" or "Partial") || plan.Text is null)
                throw new InvalidOperationException("NO WRITE: файл не соответствует проверенной схеме установщика Hub.");
        }
        else
        {
            if (plan.RuleId != "inexigible-v1" || plan.State is not ("Unpatched" or "Partial"))
                throw new InvalidOperationException("NO WRITE: компонент не соответствует проверенной схеме ineligible -> inexigible.");
        }
        string temporary = path + ".gx-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ct.ThrowIfCancellationRequested();
            if (component == "VsCode")
            {
                WriteBytesDurably(temporary, plan.Text!);
            }
            else
            {
                int replaced = StreamReplaceBytes(path, temporary, FieldFromBytes, FieldToBytes);
                if (replaced == 0) throw new IOException("Не найдено вхождений поля ineligible для замены.");
            }
            using (var check = File.OpenRead(temporary))
                if (Analyze(check, component).State != "Patched") throw new IOException("Проверка подготовленного файла после патча не прошла.");
            if (Hash(path) != originalHash) throw new IOException("Установщик изменился во время операции. Запись отменена.");
            string directory = Store(path);
            Directory.CreateDirectory(directory);
            string backup = Path.Combine(directory, originalHash + ".bin");
            EnsureBackup(path, backup, originalHash);
            string manifest = Path.Combine(directory, "current.json");
            string manifestTemp = manifest + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string? previous = File.Exists(manifest) ? File.ReadAllText(manifest) : null;
            bool committed = false;
            try
            {
                WriteBytesDurably(manifestTemp, Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(new AntigravityBackup(1, path, originalHash, Hash(temporary), component))));
                ct.ThrowIfCancellationRequested();
                if (Hash(path) != originalHash) throw new IOException("Установщик обновился до записи. Операция отменена.");
                File.Move(manifestTemp, manifest, true);
                committed = true;
                TransactionCheckpointForTests?.Invoke("Apply.ManifestCommitted");
                File.Replace(temporary, path, null);
                TransactionCheckpointForTests?.Invoke("Apply.TargetReplaced");
                if (Hash(path) != JsonDocument.Parse(File.ReadAllText(manifest)).RootElement.GetProperty("PatchedHash").GetString())
                    throw new IOException("Проверка установленного файла после записи не прошла.");
            }
            catch
            {
                if (committed)
                {
                    if (previous is null) File.Delete(manifest);
                    else { WriteBytesDurably(manifestTemp, Encoding.UTF8.GetBytes(previous)); File.Move(manifestTemp, manifest, true); }
                }
                throw;
            }
            finally { if (File.Exists(manifestTemp)) File.Delete(manifestTemp); }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void Restore(string path, string component, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        using var operationLock = AcquireOperationLock(path, ct);
        RejectLink(path);
        CleanupTransactionTemps(path);
        var saved = ReadBackup(path, component) ?? throw new InvalidOperationException("Нет проверенной резервной копии для текущей версии. Откат старой версии запрещён.");
        string temporary = path + ".gx-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            CopyFileDurably(Path.Combine(Store(path), saved.OriginalHash + ".bin"), temporary);
            if (Hash(temporary) != saved.OriginalHash) throw new IOException("Резервная копия повреждена.");
            ct.ThrowIfCancellationRequested();
            if (Hash(path) != saved.PatchedHash) throw new IOException("Приложение обновилось. Откат отменён.");
            TransactionCheckpointForTests?.Invoke("Restore.TempReady");
            File.Replace(temporary, path, null);
            TransactionCheckpointForTests?.Invoke("Restore.TargetReplaced");
            if (Hash(path) != saved.OriginalHash) throw new IOException("После атомарного восстановления контрольная сумма не совпала.");
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void RejectLink(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("Пути через символические ссылки и junction не поддерживаются.");
    }
}
