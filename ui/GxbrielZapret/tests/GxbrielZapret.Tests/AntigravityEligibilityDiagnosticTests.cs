using GxbrielZapret.Services.Platform;
using System.IO;
using System.Text;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityEligibilityDiagnosticTests
{
    private static EligibilityEvidence Classify(string line) =>
        AntigravityServerDiagnostic.Classify(line, "fixture log", DateTime.UnixEpoch.AddMinutes(5));

    [Theory]
    [InlineData("Your current account is not eligible for Antigravity", EligibilityCategory.AccountIneligible)]
    [InlineData("ACCOUNT_INELIGIBLE", EligibilityCategory.AccountIneligible)]
    [InlineData("Your current account is not eligible for Antigravity, because it is not currently available in your location.", EligibilityCategory.RegionNotSupported)]
    [InlineData("failure_kind=ineligible", EligibilityCategory.AccountIneligible)]
    [InlineData("{\"failure_kind\":\"ineligible\"}", EligibilityCategory.AccountIneligible)]
    [InlineData("VALIDATION_REQUIRED", EligibilityCategory.ValidationRequired)]
    [InlineData("Verify your account to continue", EligibilityCategory.ValidationRequired)]
    [InlineData("LOCATION_NOT_ELIGIBLE", EligibilityCategory.RegionNotSupported)]
    [InlineData("HTTP 401 UNAUTHENTICATED", EligibilityCategory.AuthenticationFailed)]
    [InlineData("HTTP 429", EligibilityCategory.RateLimited)]
    [InlineData("QUOTA_EXCEEDED", EligibilityCategory.QuotaExceeded)]
    [InlineData("HTTP 503", EligibilityCategory.ServiceUnavailable)]
    [InlineData("HTTP 500", EligibilityCategory.ServiceUnavailable)]
    [InlineData("HTTP 403", EligibilityCategory.EligibilityUnknown)]
    [InlineData("generic ineligible", EligibilityCategory.EligibilityUnknown)]
    [InlineData("no useful evidence", EligibilityCategory.EligibilityUnknown)]
    public void ServerEvidenceIsClassifiedWithoutGuessingFromGenericHttpOrToken(string input, EligibilityCategory expected)
    {
        var evidence = Classify(input);
        Assert.Equal(expected, evidence.Category);
        Assert.Equal("fixture log", evidence.Source);
        Assert.Equal(DateTime.UnixEpoch.AddMinutes(5), evidence.ObservedAtUtc);
        Assert.False(string.IsNullOrWhiteSpace(evidence.SafeAction));
    }

    [Fact]
    public void AuthStatusFalseAndAgeAndAccountTypeAreRecognized()
    {
        Assert.Equal(EligibilityCategory.AuthenticationFailed, Classify("GetAuthStatus response valid=false").Category);
        Assert.Equal(EligibilityCategory.AuthenticationFailed, Classify("{\"GetAuthStatus\":{\"valid\":false}}").Category);
        Assert.Equal(EligibilityCategory.AgeVerificationRequired, Classify("AGE_VERIFICATION_REQUIRED").Category);
        Assert.Equal(EligibilityCategory.AccountTypeUnsupported, Classify("ACCOUNT_TYPE_UNSUPPORTED").Category);
        Assert.Equal(EligibilityCategory.NetworkError, Classify("TLS handshake failed").Category);
    }

    [Fact]
    public void NewerOAuthSuccessCannotEraseLaterEligibilityDenial()
    {
        var evidence = AntigravityServerDiagnostic.Classify(
            "GetAuthStatus response valid=true\nYour current account is not eligible for Antigravity",
            "fixture", DateTime.UnixEpoch.AddMinutes(2));
        Assert.Equal(EligibilityCategory.AccountIneligible, evidence.Category);
    }

    [Fact]
    public void NewestEvidenceWinsAndStaleOrMissingEvidenceIsNotTested()
    {
        var newest = AntigravityServerDiagnostic.Classify(
            "LOCATION_NOT_ELIGIBLE\nordinary request started\nHTTP 429 rate limit", "fixture", DateTime.UnixEpoch);
        Assert.Equal(EligibilityCategory.RateLimited, newest.Category);
        var stale = AntigravityServerDiagnostic.Classify("LOCATION_NOT_ELIGIBLE", "stale log", DateTime.UnixEpoch, fresh: false);
        Assert.Equal(EligibilityCategory.NotTested, stale.Category);
        Assert.False(stale.IsFresh);
    }

    [Fact]
    public void TimestampedStaleDenialCannotOverrideNewerNonEligibilityActivity()
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        var evidence = AntigravityServerDiagnostic.Classify(
            "2026-12-14T10:00:00Z ERROR LOCATION_NOT_ELIGIBLE\n2026-12-15T11:59:00Z INFO request started",
            "fixture log", now, fresh: true, referenceUtc: now);
        Assert.Equal(EligibilityCategory.EligibilityUnknown, evidence.Category);
        Assert.Equal("NO_ELIGIBILITY_EVIDENCE", evidence.Code);
    }

    [Fact]
    public void LargeTruncatedLogReadsOnlyBoundedTailAndDoesNotTrustOldDenial()
    {
        string root = Path.Combine(Path.GetTempPath(), "ag-log-" + Guid.NewGuid().ToString("N"));
        string logDirectory = Path.Combine(root, "Antigravity", "logs");
        Directory.CreateDirectory(logDirectory);
        string path = Path.Combine(logDirectory, "language_server.log");
        DateTime now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                byte[] staleDenial = Encoding.UTF8.GetBytes("2026-12-15T10:00:00Z LOCATION_NOT_ELIGIBLE\n");
                stream.Write(staleDenial);
                stream.Write(Enumerable.Repeat((byte)'x', 300_000).ToArray());
                // Include invalid UTF-8 and a truncated record in the retained tail.
                stream.Write(new byte[] { 0xC3, 0x28 });
                byte[] truncated = Encoding.UTF8.GetBytes("\n2026-12-15T11:59:00Z {\"request\":\"started\"");
                stream.Write(truncated);
            }
            File.SetLastWriteTimeUtc(path, now);

            var evidence = AntigravityServerDiagnostic.ReadEvidence(root, now, root, root);

            Assert.Equal(EligibilityCategory.EligibilityUnknown, evidence.Category);
            Assert.Equal("NO_ELIGIBILITY_EVIDENCE", evidence.Code);
            Assert.True(evidence.IsFresh);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("HTTP 400", EligibilityCategory.EligibilityUnknown)]
    [InlineData("HTTP 403", EligibilityCategory.EligibilityUnknown)]
    [InlineData("HTTP 429", EligibilityCategory.RateLimited)]
    [InlineData("HTTP 500", EligibilityCategory.ServiceUnavailable)]
    [InlineData("HTTP 502", EligibilityCategory.ServiceUnavailable)]
    [InlineData("HTTP 503", EligibilityCategory.ServiceUnavailable)]
    public void HttpStatusAloneNeverInventsEligibilityCause(string input, EligibilityCategory expected)
        => Assert.Equal(expected, Classify(input).Category);

    [Fact]
    public void ExportSanitizerRemovesCredentialsCookiesEmailAndLocalPaths()
    {
        const string raw = "Authorization: Bearer abc.def.ghi cookie=secret refresh_token=refreshSecret " +
            "user@example.com C:\\Users\\alice\\AppData\\token.txt https://name:password@localhost:8080";
        string clean = AntigravityReportSanitizer.Sanitize(raw);
        Assert.DoesNotContain("abc.def.ghi", clean);
        Assert.DoesNotContain("secret", clean);
        Assert.DoesNotContain("refreshSecret", clean);
        Assert.DoesNotContain("user@example.com", clean);
        Assert.DoesNotContain("C:\\Users\\alice", clean);
        Assert.DoesNotContain("name:password", clean);
    }

    [Fact]
    public void ExportSanitizerRedactsJsonTokensAndAccountIdentifiers()
    {
        const string raw = "{\"access_token\":\"jsonAccessSecret\",\"refresh_token\":\"jsonRefreshSecret\",\"id_token\":\"jwtSecret\",\"account_id\":\"accountSecret\",\"email\":\"person@example.org\"}";
        string clean = AntigravityReportSanitizer.Sanitize(raw);
        Assert.DoesNotContain("jsonAccessSecret", clean);
        Assert.DoesNotContain("jsonRefreshSecret", clean);
        Assert.DoesNotContain("jwtSecret", clean);
        Assert.DoesNotContain("accountSecret", clean);
        Assert.DoesNotContain("person@example.org", clean);
    }

    [Fact]
    public void ExportSanitizesEveryRawStepFieldAndEligibilitySource()
    {
        const string secret = "refreshValue987";
        var report = new AntigravityDoctorReport(DateTime.UnixEpoch,
            [new DoctorStepResult("Authorization: Bearer token987", DoctorStepStatus.Warning,
                "cookie=session987", "account_id=account987 email user@example.net C:\\Users\\alice\\secret.log",
                "https://name:password@localhost:443")],
            TransportOk: false, ModelVerified: false,
            Eligibility: new EligibilityEvidence(EligibilityCategory.EligibilityUnknown, "low", "access_token=" + secret,
                DateTime.UnixEpoch, "id_token=id987", "Check user@example.net", true));

        string exported = report.ExportRedactedSummary();

        foreach (string value in new[] { "token987", "session987", "account987", "user@example.net", "C:\\Users\\alice", "password", secret, "id987" })
            Assert.DoesNotContain(value, exported);
    }
    [Fact]
    public void ExportIncludesBuildAndDoesNotPromoteNetworkToModelSuccess()
    {
        var report = new AntigravityDoctorReport(DateTime.UnixEpoch,
            [new DoctorStepResult("Model availability", DoctorStepStatus.Unverified, "NOT_TESTED", "No prompt was sent.", "Test in official UI.")],
            TransportOk: true, ModelVerified: false, GxVersion: "1.2.3");
        string exported = report.ExportRedactedSummary();
        Assert.Contains("GXBRIEL: 1.2.3", exported);
        Assert.Contains("Transport: OK | Model: UNVERIFIED", exported);
        Assert.Contains("NOT_TESTED", exported);
    }
}
