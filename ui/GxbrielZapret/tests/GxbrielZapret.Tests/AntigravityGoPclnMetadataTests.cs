using System.Buffers.Binary;
using System.IO;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityGoPclnMetadataTests
{
    private static byte[] Header(uint magic = 0xFFFFFFF1, byte pointerBytes = 8, ulong functions = 42)
    {
        var bytes = new byte[AntigravityGoPclnMetadata.HeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, magic);
        bytes[6] = 1;
        bytes[7] = pointerBytes;
        if (pointerBytes == 8)
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8, 8), functions);
        else if (pointerBytes == 4)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), checked((uint)functions));
        return bytes;
    }

    [Theory]
    [InlineData(0xFFFFFFFAu, "Go 1.16")]
    [InlineData(0xFFFFFFF0u, "Go 1.18")]
    [InlineData(0xFFFFFFF1u, "Go 1.20+")]
    public void RecognizesKnownHeaderFamiliesWithoutClaimingExactGoVersion(uint magic, string expected)
    {
        Assert.True(AntigravityGoPclnMetadata.TryParseHeader(Header(magic), out var header));
        Assert.Equal(expected, header.FormatFamily);
        Assert.Equal(8, header.PointerBytes);
        Assert.Equal((ulong)42, header.FunctionCount);
    }

    [Fact]
    public void SupportsFourBytePointerFormat()
    {
        Assert.True(AntigravityGoPclnMetadata.TryParseHeader(Header(pointerBytes: 4), out var header));
        Assert.Equal(4, header.PointerBytes);
    }

    [Fact]
    public void RejectsMalformedAndAmbiguousHeaders()
    {
        var badMagic = Header(0x12345678);
        var badPadding = Header(); badPadding[5] = 1;
        var badStride = Header(); badStride[6] = 0;
        var badPointer = Header(); badPointer[7] = 2;
        Assert.False(AntigravityGoPclnMetadata.TryParseHeader(badMagic, out _));
        Assert.False(AntigravityGoPclnMetadata.TryParseHeader(badPadding, out _));
        Assert.False(AntigravityGoPclnMetadata.TryParseHeader(badStride, out _));
        Assert.False(AntigravityGoPclnMetadata.TryParseHeader(badPointer, out _));
        Assert.False(AntigravityGoPclnMetadata.TryParseHeader(Header(functions: 0), out _));
        Assert.False(AntigravityGoPclnMetadata.TryParseHeader(Header(functions: 10_000_001), out _));
        Assert.False(AntigravityGoPclnMetadata.TryParseHeader(new byte[12], out _));
    }

    [Fact]
    public void ScansAcrossChunkBoundaryAndRestoresPosition()
    {
        var data = new byte[65536 + 100];
        Header().CopyTo(data, 65530);
        using var stream = new MemoryStream(data);
        stream.Position = 14;
        var matches = AntigravityGoPclnMetadata.ScanSection(stream, 0, data.Length);
        Assert.Single(matches);
        Assert.Equal(65530, matches[0].Offset);
        Assert.Equal(14, stream.Position);
    }

    [Fact]
    public void ScanLimitsCandidatesAndDoesNotModifySourceBytes()
    {
        var data = new byte[200];
        Header().CopyTo(data, 15);
        Header().CopyTo(data, 70);
        Header().CopyTo(data, 150);
        byte[] before = (byte[])data.Clone();
        using var stream = new MemoryStream(data, writable: false);
        var matches = AntigravityGoPclnMetadata.ScanSection(stream, 0, data.Length, maxCandidates: 2);
        Assert.Equal(2, matches.Count);
        Assert.Equal(before, data);
    }

    [Fact]
    public void InvalidSectionBoundsFailClosed()
    {
        using var stream = new MemoryStream(new byte[100], writable: false);
        Assert.Throws<InvalidDataException>(() => AntigravityGoPclnMetadata.ScanSection(stream, 90, 20));
        Assert.Throws<InvalidDataException>(() => AntigravityGoPclnMetadata.ScanSection(stream, -1, 20));
        Assert.Throws<ArgumentOutOfRangeException>(() => AntigravityGoPclnMetadata.ScanSection(stream, 0, 20, maxCandidates: 0));
    }
}
