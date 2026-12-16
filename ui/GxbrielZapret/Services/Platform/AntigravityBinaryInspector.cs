using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace GxbrielZapret.Services.Platform;

internal sealed record AntigravityBinaryInspection(bool IsPe, bool IsX64, long Length, string Sha256, string? Error = null);

/// <summary>Strict, read-only PE precondition for Antigravity analysis.</summary>
internal static class AntigravityBinaryInspector
{
    internal static AntigravityBinaryInspection Inspect(Stream input)
    {
        if (!input.CanSeek || input.Length < 64) return Invalid("Поток слишком мал или не поддерживает поиск.");
        input.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(input));
        input.Position = 0;
        try
        {
            using var reader = new PEReader(input, PEStreamOptions.LeaveOpen);
            var headers = reader.PEHeaders;
            if (headers.CoffHeader is null || headers.PEHeader is null) return Invalid("Отсутствуют обязательные PE-заголовки.", hash);
            foreach (var section in headers.SectionHeaders)
            {
                long end = (long)section.PointerToRawData + section.SizeOfRawData;
                if (section.PointerToRawData < 0 || section.SizeOfRawData < 0 || end > input.Length)
                    return Invalid("Таблица секций выходит за границы файла.", hash);
            }
            return new(true, headers.CoffHeader.Machine == Machine.Amd64, input.Length, hash);
        }
        catch (BadImageFormatException ex) { return Invalid("Повреждённый PE: " + ex.Message, hash); }
        catch (IOException ex) { return Invalid("Ошибка чтения PE: " + ex.Message, hash); }
    }

    private static AntigravityBinaryInspection Invalid(string error, string hash = "")
        => new(false, false, 0, hash, error);
}
