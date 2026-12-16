using System.Buffers.Binary;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityGoPeAndLifecycleTests
{
    private static byte[] BuildPeFixture(Machine machine, byte[] rdataPayload, bool corruptSectionOutOfBounds = false)
    {
        // Minimal valid PE32+ / PE with a single .rdata initialized-data section
        const int peHeaderOffset = 0x80;
        const int optHeaderSize = 0xF0;
        const int sectionTableOffset = peHeaderOffset + 4 + 20 + optHeaderSize;
        const int rawDataOffset = 0x400;

        int totalSize = rawDataOffset + Math.Max(0x200, rdataPayload.Length);
        byte[] pe = new byte[totalSize];

        // DOS header
        pe[0] = (byte)'M';
        pe[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(0x3C), peHeaderOffset);

        // PE signature
        pe[peHeaderOffset] = (byte)'P';
        pe[peHeaderOffset + 1] = (byte)'E';

        // COFF header
        int coff = peHeaderOffset + 4;
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(coff), (ushort)machine);
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(coff + 2), 1); // NumberOfSections
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(coff + 16), optHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(coff + 18), 0x0022); // Executable | LargeAddressAware

        // Optional header (PE32+)
        int opt = coff + 20;
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(opt), 0x020B);
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(opt + 0x38), 0x2000); // SizeOfImage
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(opt + 0x3C), rawDataOffset); // SizeOfHeaders

        // Section header: .rdata
        Encoding.ASCII.GetBytes(".rdata").CopyTo(pe, sectionTableOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(sectionTableOffset + 8), (uint)rdataPayload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(sectionTableOffset + 12), 0x1000);
        uint rawSize = corruptSectionOutOfBounds ? (uint)(totalSize * 4) : (uint)(totalSize - rawDataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(sectionTableOffset + 16), rawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(sectionTableOffset + 20), rawDataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(pe.AsSpan(sectionTableOffset + 36),
            (uint)(SectionCharacteristics.ContainsInitializedData | SectionCharacteristics.MemRead));

        rdataPayload.CopyTo(pe, rawDataOffset);
        return pe;
    }

    private static byte[] BuildPclnHeader(uint magic, int pointerBytes, ulong funcCount)
    {
        byte[] header = new byte[AntigravityGoPclnMetadata.HeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(header, magic);
        header[6] = 1;
        header[7] = (byte)pointerBytes;
        if (pointerBytes == 8)
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8, 8), funcCount);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), (uint)funcCount);
        return header;
    }

    [Theory]
    [InlineData("2.39.0", AntigravityVersionSupport.SupportedReadOnly)]
    [InlineData("2.40.0", AntigravityVersionSupport.SupportedReadOnly)]
    [InlineData("2.41.1", AntigravityVersionSupport.SupportedReadOnly)]
    [InlineData("2.99.0", AntigravityVersionSupport.Unsupported)]
    public void VersionGuardClassifiesSupportedAndUnsupportedVersions(string version, AntigravityVersionSupport expected)
    {
        byte[] payload = BuildPclnHeader(0xFFFFFFF1, 8, 1200);
        byte[] pe = BuildPeFixture(Machine.Amd64, payload);
        using var ms = new MemoryStream(pe);

        var result = AntigravityGoPeAnalyzer.Analyze(ms, "LanguageServer", version, hasValidAuthenticode: true);

        Assert.Equal(expected, result.VersionSupport);
        Assert.Equal("Go 1.20+", result.GoAbiFamily);
        Assert.Equal(AntigravityBinaryArchitecture.X64, result.Architecture);
        Assert.False(result.IsWriteAllowed);
    }

    [Fact]
    public void Arm64FixtureIsReadOnlyUnknownAndNeverAllowsWrites()
    {
        byte[] payload = BuildPclnHeader(0xFFFFFFF1, 8, 900);
        byte[] pe = BuildPeFixture(Machine.Arm64, payload);
        using var ms = new MemoryStream(pe);

        var result = AntigravityGoPeAnalyzer.Analyze(ms, "Agy", "2.40.0");

        Assert.Equal(AntigravityBinaryArchitecture.Arm64, result.Architecture);
        Assert.Equal(AntigravityBinaryClassification.Unknown, result.Classification);
        Assert.False(result.IsWriteAllowed);
    }

    [Fact]
    public void DamagedSectionTableReturnsUnknownAndNeverAuthorizesWrites()
    {
        byte[] pe = BuildPeFixture(Machine.Amd64, BuildPclnHeader(0xFFFFFFF1, 8, 500), corruptSectionOutOfBounds: true);
        using var ms = new MemoryStream(pe);

        var result = AntigravityGoPeAnalyzer.Analyze(ms, "LanguageServer", "2.40.0");

        Assert.Equal(AntigravityBinaryClassification.Unknown, result.Classification);
        Assert.False(result.IsWriteAllowed);
    }

    [Fact]
    public void MultiplePclnHeadersAreFlaggedAsMixedAndReadOnly()
    {
        byte[] h1 = BuildPclnHeader(0xFFFFFFFA, 8, 400); // Go 1.16
        byte[] h2 = BuildPclnHeader(0xFFFFFFF1, 8, 800); // Go 1.20+
        byte[] payload = [.. h1, 0, 0, 0, 0, .. h2];
        byte[] pe = BuildPeFixture(Machine.Amd64, payload);
        using var ms = new MemoryStream(pe);

        var result = AntigravityGoPeAnalyzer.Analyze(ms, "Agy", "2.41.1");

        Assert.Equal(AntigravityBinaryClassification.Mixed, result.Classification);
        Assert.Equal(2, result.PclnCandidateCount);
        Assert.False(result.IsWriteAllowed);
    }

    [Fact]
    public void ThirdPartyAndMixedPatchMarkersAreClassifiedWithoutAllowingWrites()
    {
        byte[] thirdParty = BuildPeFixture(Machine.Amd64, Encoding.ASCII.GetBytes("inexigible AG_LS_PROXY"));
        using (var ms1 = new MemoryStream(thirdParty))
        {
            var r1 = AntigravityGoPeAnalyzer.Analyze(ms1, "Agy", "2.40.0");
            Assert.Equal(AntigravityBinaryClassification.ThirdPartyModified, r1.Classification);
            Assert.False(r1.IsWriteAllowed);
        }

        byte[] mixed = BuildPeFixture(Machine.Amd64, Encoding.ASCII.GetBytes("inexigible ineligible"));
        using (var ms2 = new MemoryStream(mixed))
        {
            var r2 = AntigravityGoPeAnalyzer.Analyze(ms2, "Agy", "2.40.0");
            Assert.Equal(AntigravityBinaryClassification.Mixed, r2.Classification);
            Assert.False(r2.IsWriteAllowed);
        }
    }

    [Fact]
    public void LifecycleReportSeparatesLocalPatchRouteAccountEligibilityAndModelResponse()
    {
        var status = new AntigravityStatusResult();
        status.VsCode.Path = @"C:\Antigravity\resources\app\extensions\agy\vscode\extension.js";
        status.VsCode.State = "Patched";
        status.VsCode.PatchRule = "hub-installer-1.11-v1";

        var report = AntigravityLifecycleReport.FromStatus(
            status,
            routeVerified: AntigravityStageOutcome.Passed,
            accountEligible: AntigravityStageOutcome.BlockedByServer,
            modelResponseConfirmed: AntigravityStageOutcome.NotTested);

        Assert.True(report.Installed);
        Assert.True(report.Recognized);
        Assert.Equal(AntigravityStageOutcome.Passed, report.LocalPatchApplied);
        Assert.Equal(AntigravityStageOutcome.Passed, report.RouteVerified);
        Assert.Equal(AntigravityStageOutcome.BlockedByServer, report.AccountEligible);
        Assert.Equal(AntigravityStageOutcome.NotTested, report.ModelResponseConfirmed);
    }
}
