using System.IO;
using System.Reflection.PortableExecutable;

namespace GxbrielZapret.Services.Platform;

public enum AntigravityBinaryClassification
{
    Pristine,
    LegacyModified,
    ThirdPartyModified,
    Unknown,
    Mixed
}

public enum AntigravityBinaryArchitecture
{
    X64,
    Arm64,
    Unknown
}

public enum AntigravityVersionSupport
{
    SupportedReadOnly,
    Unsupported
}

public sealed record AntigravityGoPeAnalysisResult(
    AntigravityBinaryClassification Classification,
    AntigravityBinaryArchitecture Architecture,
    Version? VersionTuple,
    AntigravityVersionSupport VersionSupport,
    string Sha256,
    string? GoAbiFamily,
    int PclnCandidateCount,
    bool HasValidAuthenticode,
    bool IsWriteAllowed,
    string Reason);

/// <summary>
/// Version-aware, strictly read-only Go PE/CLI analyzer for Antigravity components (2.39.0 / 2.40.0 / 2.41.1).
/// Never authorizes binary writes on Unknown, Mixed, ARM64, or unsupported versions.
/// </summary>
internal static class AntigravityGoPeAnalyzer
{
    private static readonly Version MinSupported = new(2, 39, 0);
    private static readonly Version MaxSupported = new(2, 41, 99);

    internal static AntigravityGoPeAnalysisResult Analyze(
        Stream stream,
        string component,
        string? versionString = null,
        bool hasValidAuthenticode = false)
    {
        var inspection = AntigravityBinaryInspector.Inspect(stream);
        Version? parsedVersion = TryParseVersionTuple(versionString);
        var versionSupport = parsedVersion is not null && parsedVersion >= MinSupported && parsedVersion <= MaxSupported
            ? AntigravityVersionSupport.SupportedReadOnly
            : AntigravityVersionSupport.Unsupported;

        if (!inspection.IsPe)
        {
            return new(
                AntigravityBinaryClassification.Unknown,
                AntigravityBinaryArchitecture.Unknown,
                parsedVersion,
                versionSupport,
                inspection.Sha256,
                GoAbiFamily: null,
                PclnCandidateCount: 0,
                HasValidAuthenticode: hasValidAuthenticode,
                IsWriteAllowed: false,
                Reason: inspection.Error ?? "Invalid PE container.");
        }

        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        var arch = pe.PEHeaders.CoffHeader.Machine switch
        {
            Machine.Amd64 => AntigravityBinaryArchitecture.X64,
            Machine.Arm64 => AntigravityBinaryArchitecture.Arm64,
            _ => AntigravityBinaryArchitecture.Unknown
        };

        var pclnMatches = AntigravityGoPclnMetadata.InspectPe(stream, pe.PEHeaders);
        string? goAbi = pclnMatches.Count > 0 ? pclnMatches[0].FormatFamily : null;

        if (arch != AntigravityBinaryArchitecture.X64)
        {
            return new(
                AntigravityBinaryClassification.Unknown,
                arch,
                parsedVersion,
                versionSupport,
                inspection.Sha256,
                goAbi,
                pclnMatches.Count,
                hasValidAuthenticode,
                IsWriteAllowed: false,
                Reason: $"Schema inspection is read-only and x64-only; architecture is {arch}.");
        }

        if (pclnMatches.Count > 1)
        {
            return new(
                AntigravityBinaryClassification.Mixed,
                arch,
                parsedVersion,
                versionSupport,
                inspection.Sha256,
                goAbi,
                pclnMatches.Count,
                hasValidAuthenticode,
                IsWriteAllowed: false,
                Reason: $"Multiple Go pclntab headers detected ({pclnMatches.Count}); layout is ambiguous.");
        }

        if (AntigravityPatchEngine.InspectAlternativePatch(stream) is { } alt)
        {
            var cls = alt.State == "ExternalPartial"
                ? AntigravityBinaryClassification.Mixed
                : AntigravityBinaryClassification.ThirdPartyModified;
            return new(
                cls,
                arch,
                parsedVersion,
                versionSupport,
                inspection.Sha256,
                goAbi,
                pclnMatches.Count,
                hasValidAuthenticode,
                IsWriteAllowed: false,
                Reason: alt.Details);
        }

        var region = AntigravityRegionSchema.Analyze(stream, pe.PEHeaders);
        var codeAssist = string.Equals(component, "Agy", StringComparison.OrdinalIgnoreCase)
            ? AntigravityCodeAssistSchema.Analyze(stream, pe.PEHeaders)
            : null;

        if (region?.State == "LegacyModified" || codeAssist?.State == "LegacyModified")
        {
            return new(
                AntigravityBinaryClassification.LegacyModified,
                arch,
                parsedVersion,
                versionSupport,
                inspection.Sha256,
                goAbi,
                pclnMatches.Count,
                hasValidAuthenticode,
                IsWriteAllowed: false,
                Reason: "Legacy GX schema modification detected; read-only inspection only.");
        }

        if (region?.State == "Unknown" || codeAssist?.State == "Unknown")
        {
            return new(
                AntigravityBinaryClassification.Unknown,
                arch,
                parsedVersion,
                versionSupport,
                inspection.Sha256,
                goAbi,
                pclnMatches.Count,
                hasValidAuthenticode,
                IsWriteAllowed: false,
                Reason: "Schema markers are ambiguous or unknown.");
        }

        if (region is not null && (component != "Agy" || codeAssist is not null))
        {
            return new(
                AntigravityBinaryClassification.Pristine,
                arch,
                parsedVersion,
                versionSupport,
                inspection.Sha256,
                goAbi,
                pclnMatches.Count,
                hasValidAuthenticode,
                IsWriteAllowed: false,
                Reason: hasValidAuthenticode
                    ? "Signed pristine binary recognized (read-only)."
                    : "Unmodified schema recognized (read-only; Authenticode not verified).");
        }

        return new(
            AntigravityBinaryClassification.Unknown,
            arch,
            parsedVersion,
            versionSupport,
            inspection.Sha256,
            goAbi,
            pclnMatches.Count,
            hasValidAuthenticode,
            IsWriteAllowed: false,
            Reason: "No supported Antigravity schema matched.");
    }

    internal static Version? TryParseVersionTuple(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string clean = raw.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOfAny(['-', '+']);
        if (dash >= 0) clean = clean[..dash];
        return Version.TryParse(clean, out var v) ? v : null;
    }
}
