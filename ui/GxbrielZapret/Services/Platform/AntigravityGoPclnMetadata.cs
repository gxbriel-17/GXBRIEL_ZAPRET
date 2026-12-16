using System.Buffers.Binary;
using System.IO;
using System.Reflection.PortableExecutable;

namespace GxbrielZapret.Services.Platform;

/// <summary>
/// Bounded, read-only recognition of Go pclntab headers in PE initialized-data sections.
/// This is a format fingerprint, NOT a patch signature and NOT evidence of account access.
/// </summary>
internal static class AntigravityGoPclnMetadata
{
    internal const int HeaderBytes = 24;
    private const int ChunkBytes = 64 * 1024;
    private const ulong MaxReasonableFunctions = 10_000_000;

    internal readonly record struct Candidate(long Offset, string FormatFamily, int PointerBytes, ulong FunctionCount);

    internal static bool TryParseHeader(ReadOnlySpan<byte> input, out Candidate candidate)
    {
        candidate = default;
        if (input.Length < HeaderBytes)
            return false;

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(input);
        string? family = magic switch
        {
            0xFFFFFFFA => "Go 1.16",
            0xFFFFFFF0 => "Go 1.18",
            0xFFFFFFF1 => "Go 1.20+",
            _ => null
        };
        if (family is null || input[4] != 0 || input[5] != 0 ||
            input[6] is not (1 or 4) || input[7] is not (4 or 8))
            return false;

        int pointerBytes = input[7];
        ulong functionCount = pointerBytes == 8
            ? BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(8, 8))
            : BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(8, 4));
        if (functionCount is 0 or > MaxReasonableFunctions)
            return false;

        candidate = new Candidate(0, family, pointerBytes, functionCount);
        return true;
    }

    /// <summary>
    /// Reads at most one small chunk plus overlap. A header crossing a chunk boundary
    /// is recognized exactly once; malformed or out-of-range data cannot authorize writes.
    /// </summary>
    internal static IReadOnlyList<Candidate> ScanSection(Stream stream, long start, long length, int maxCandidates = 2)
    {
        if (!stream.CanRead || !stream.CanSeek)
            throw new ArgumentException("A readable seekable stream is required.", nameof(stream));
        if (maxCandidates < 1)
            throw new ArgumentOutOfRangeException(nameof(maxCandidates));
        if (start < 0 || length < 0 || start > stream.Length || length > stream.Length - start)
            throw new InvalidDataException("Go metadata section extends outside the file.");

        var result = new List<Candidate>();
        var buffer = new byte[ChunkBytes + HeaderBytes - 1];
        long end = start + length;
        long saved = stream.Position;
        try
        {
            for (long position = start; position < end; position += ChunkBytes)
            {
                int windowBytes = (int)Math.Min(buffer.Length, end - position);
                int primaryBytes = (int)Math.Min(ChunkBytes, end - position);
                stream.Position = position;
                stream.ReadExactly(buffer.AsSpan(0, windowBytes));

                for (int i = 0; i < primaryBytes && i + HeaderBytes <= windowBytes; i++)
                {
                    if (!TryParseHeader(buffer.AsSpan(i, HeaderBytes), out var candidate))
                        continue;
                    result.Add(candidate with { Offset = position + i });
                    if (result.Count >= maxCandidates)
                        return result;
                }
            }
        }
        finally
        {
            stream.Position = saved;
        }
        return result;
    }

    internal static IReadOnlyList<Candidate> InspectPe(Stream stream, PEHeaders headers)
    {
        var result = new List<Candidate>();
        foreach (var section in headers.SectionHeaders)
        {
            if ((section.SectionCharacteristics & SectionCharacteristics.ContainsInitializedData) == 0 ||
                (section.SectionCharacteristics & SectionCharacteristics.MemExecute) != 0)
                continue;

            var matches = ScanSection(stream, section.PointerToRawData, section.SizeOfRawData);
            result.AddRange(matches);
            if (result.Count >= 2)
                break;
        }
        return result;
    }
}
