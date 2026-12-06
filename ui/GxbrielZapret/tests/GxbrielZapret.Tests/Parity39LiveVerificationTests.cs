using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Strategies;
using GxbrielZapret.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace GxbrielZapret.Tests;

[Trait("Category", "LiveNetwork")]
public class Parity39LiveVerificationTests
{
    private readonly ITestOutputHelper _output;

    public Parity39LiveVerificationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private sealed record SingleStrategyResult(
        string Timestamp,
        string InterfaceName,
        string StrategyId,
        string StrategyName,
        int Pid,
        bool EngineReady,
        string CommandLine,
        string OldRawResults,
        bool LegacyHttpOnlyWorkHeuristic,
        string NewRawResults,
        bool CanonicalTargetsPass,
        bool ProductionWork,
        string RealServiceValidation,
        long CandidateDurationMs
    );

    private sealed record FastPickTrial(int Sample, int CandidatesTried, long? TimeToFirstWorkMs, string? FirstWorkStrategy, string Detail);
    private sealed record StrategyApplicationAttempt(bool EngineStarted, bool CanonicalTargetsPass, bool ProductionWork, string Detail, long ElapsedMs);

    [LiveNetworkFact]
    public async Task Run_Clean_Controlled_39_ApplicationFlowBenchmark()
    {
        var allStrategies = ReferenceStrategyCatalog.All;
        Assert.Equal(39, allStrategies.Count);

        string runTimestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz");
        string activeInterface = GetActiveInterfaceName();
        string curlVersion = GetCurlVersion();

        // 1. Run baseline without bypass
        _output.WriteLine($"[BASELINE] Probing baseline without bypass on {activeInterface}...");
        var (baseYt, baseVid, baseImg, baseDc, baseGat) = await ProbeAllEndpointsAsync();
        var baselineFlows = await ApplicationFlowProbe.CheckAsync(AutoScope.Both, CancellationToken.None);
        bool baselineCanonical = CanonicalTargetsPass(baseYt, baseVid, baseImg, baseDc, baseGat);
        string baselineSummary = $"YouTube: {baseYt.code} (exit={baseYt.exitCode}), Video: {baseVid.code} (exit={baseVid.exitCode}), " +
                                 $"Img: {baseImg.code} (exit={baseImg.exitCode}), Discord API: {baseDc.code} (exit={baseDc.exitCode}), " +
                                 $"Gateway: {baseGat.code} (exit={baseGat.exitCode}); Canonical targets: {(baselineCanonical ? "PASS" : "FAIL")}; " +
                                 $"YouTube video + Discord Gateway flow: {(baselineFlows.Passes(AutoScope.Both) ? "PASS" : "NOT VERIFIED")} ({baselineFlows.Summary})";
        _output.WriteLine($"[BASELINE RESULT] {baselineSummary}");

        var results = new List<SingleStrategyResult>();

        _output.WriteLine("=========================================================================================");
        _output.WriteLine($" STARTING CLEAN CONTROLLED 39/39 APPLICATION-FLOW BENCHMARK AT {runTimestamp}");
        _output.WriteLine($" Active Interface: {activeInterface}");
        _output.WriteLine("=========================================================================================");

        foreach (var strategy in allStrategies)
        {
            string itemTime = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss");
            _output.WriteLine($"\n[{itemTime}] Evaluating {strategy.Id}: {strategy.Name}");

            var preset = strategy.ToPreset();
            var args = EngineService.BuildArguments(preset, null, gameFilter: false, bypassAll: true, forLaunch: true);
            string fullCmdLine = $"winws2.exe {string.Join(" ", args)}";

            using var runner = new ProbeEngineRunner();
            var candidateClock = Stopwatch.StartNew();
            int pid = 0;
            try
            {
                runner.Start(args);
                pid = runner.ProcessId;
                await runner.WaitReadyAsync(CancellationToken.None);

                if (!runner.IsReady)
                {
                    string firstStartDiagnostics = runner.DiagnosticOutput;
                    _output.WriteLine($"  [RETRY] Engine did not confirm WinDivert readiness for {strategy.Id} (PID was {pid}); retrying once after detach");
                    runner.Stop();
                    await Task.Delay(1000);
                    runner.Start(args);
                    pid = runner.ProcessId;
                    await runner.WaitReadyAsync(CancellationToken.None);
                    if (!runner.IsReady)
                    {
                        string startupDiagnostics = $"first attempt: {firstStartDiagnostics}; retry: {runner.DiagnosticOutput}";
                        _output.WriteLine($"  [FAIL] Engine failed to stay alive for {strategy.Id} after bounded retry (PID was {pid}): {startupDiagnostics}");
                        results.Add(new SingleStrategyResult(
                            itemTime,
                            activeInterface,
                            strategy.Id,
                            strategy.Name,
                            pid,
                            false,
                            fullCmdLine,
                            $"Engine did not become ready: {startupDiagnostics}",
                            false,
                            $"Engine did not become ready: {startupDiagnostics}",
                            false,
                            false,
                            $"N/A (WinDivert readiness failed after retry: {startupDiagnostics})",
                            0
                        ));
                        continue;
                    }
                }

                // Preserve the old heuristic only as historical comparison evidence.
                var (oldYt, oldVid, oldImg, oldDc, oldGat) = await ProbeAllEndpointsAsync();
                bool legacyHttpOnlyWork = oldYt.ok && oldVid.ok && oldImg.ok && oldDc.ok && oldGat.ok;
                string oldRaw = $"yt={oldYt.code}(exit:{oldYt.exitCode}) vid={oldVid.code}(exit:{oldVid.exitCode}) " +
                               $"img={oldImg.code}(exit:{oldImg.exitCode}) dc={oldDc.code}(exit:{oldDc.exitCode}) gat={oldGat.code}(exit:{oldGat.exitCode})";

                // Compare exact production host-response rules using the same HTTP responses.
                bool canonicalTargetsPass = CanonicalTargetsPass(oldYt, oldVid, oldImg, oldDc, oldGat);
                string newRaw = $"yt={oldYt.code} vid={oldVid.code} img={oldImg.code} dc={oldDc.code} gat={oldGat.code}; canonical={(canonicalTargetsPass ? "PASS" : "FAIL")}";

                // HTTP/TCP reachability is never WORK. Confirm actual application flows.
                string serviceValidation = "Skipped: canonical host checks failed";
                bool productionWork = false;
                if (canonicalTargetsPass)
                {
                    var flows = await ApplicationFlowProbe.CheckAsync(AutoScope.Both, CancellationToken.None);
                    productionWork = flows.Passes(AutoScope.Both);
                    serviceValidation = $"{(productionWork ? "PASS" : "NOT VERIFIED")}: {flows.Summary}";
                }
                results.Add(new SingleStrategyResult(
                    itemTime,
                    activeInterface,
                    strategy.Id,
                    strategy.Name,
                    pid,
                    true,
                    fullCmdLine,
                    oldRaw,
                    legacyHttpOnlyWork,
                    newRaw,
                    canonicalTargetsPass,
                    productionWork,
                    serviceValidation,
                    candidateClock.ElapsedMilliseconds
                ));

                _output.WriteLine($"  PID={pid} | Legacy HTTP-only heuristic={(legacyHttpOnlyWork ? "WORK" : "NOT WORK")} | " +
                                  $"Canonical targets={(canonicalTargetsPass ? "PASS" : "FAIL")} | Production application flow={(productionWork ? "WORK" : "NOT VERIFIED")} | " +
                                  $"Duration={candidateClock.Elapsed.TotalSeconds:F2}s");
            }
            finally
            {
                runner.Stop();
                await Task.Delay(400);
                candidateClock.Stop();
                if (results.Count > 0 && results[^1].StrategyId == strategy.Id)
                    results[^1] = results[^1] with { CandidateDurationMs = candidateClock.ElapsedMilliseconds };
            }
        }

        // Generate clean report
        var sb = new StringBuilder();
        sb.AppendLine("# CLEAN CONTROLLED 39-STRATEGY APPLICATION-FLOW BENCHMARK REPORT");
        sb.AppendLine();
        sb.AppendLine($"**Run Timestamp**: `{runTimestamp}`  ");
        sb.AppendLine($"**Active Network Interface**: `{activeInterface}`  ");
        sb.AppendLine($"**Baseline Without Bypass**: `{baselineSummary}`  ");
        sb.AppendLine();
        sb.AppendLine("## `curl.exe -V` System Output");
        sb.AppendLine("```text");
        sb.AppendLine(curlVersion.Trim());
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("## Operational Definitions");
        sb.AppendLine("- **Legacy HTTP-only WORK heuristic**: all five curl requests exited successfully with any HTTP status. This historical heuristic is diagnostic only and is not production WORK.");
        sb.AppendLine("- **Canonical targets pass**: all five reference HTTP targets satisfy the same expected-response rules used by production target checks.");
        sb.AppendLine("- **Production WORK**: canonical targets pass AND the production YouTube video sample reaches at least 2 MiB AND Discord Gateway sends a valid Hello.");
        sb.AppendLine();
        sb.AppendLine("## HTTP heuristic compared with production flow (controlled dataset)");
        sb.AppendLine();
        sb.AppendLine("| ID | Strategy Name | PID | Legacy HTTP Results | Legacy HTTP-only heuristic | Canonical HTTP results | Targets | Production WORK | Application Flow Details | Duration |");
        sb.AppendLine("|---|---|:---:|---|:---:|---|:---:|:---:|---|---:|");

        foreach (var r in results)
        {
            string oldVerdict = r.LegacyHttpOnlyWorkHeuristic ? "**WORK (legacy only)**" : "NOT WORK";
            string newVerdict = r.CanonicalTargetsPass ? "PASS" : "FAIL";

            sb.AppendLine($"| `{r.StrategyId}` | {r.StrategyName} | `{r.Pid}` | `{r.OldRawResults}` | {oldVerdict} | `{r.NewRawResults}` | {newVerdict} | {(r.ProductionWork ? "**WORK**" : "NOT VERIFIED")} | {r.RealServiceValidation} | {r.CandidateDurationMs / 1000d:F2}s |");
        }

        sb.AppendLine();
        sb.AppendLine("## Summary Metrics");
        sb.AppendLine($"- **Total Reference Strategies Tested**: {results.Count}");
        int startedCount = results.Count(r => r.EngineReady);
        sb.AppendLine($"- **Candidates with confirmed WinDivert readiness**: {startedCount} / {results.Count} (one bounded startup retry is allowed)");
        int legacyWorkCount = results.Count(r => r.LegacyHttpOnlyWorkHeuristic);
        int productionWorkCount = results.Count(r => r.ProductionWork);
        int falseWorkCount = results.Count(r => r.LegacyHttpOnlyWorkHeuristic && !r.ProductionWork);
        int falseBrokenCount = results.Count(r => !r.LegacyHttpOnlyWorkHeuristic && r.ProductionWork);
        sb.AppendLine($"- **Legacy HTTP-only WORK heuristic**: {legacyWorkCount} / {results.Count}");
        sb.AppendLine($"- **Production application-flow WORK**: {productionWorkCount} / {results.Count}");
        sb.AppendLine($"- **Legacy false WORK**: {falseWorkCount} candidates (HTTP heuristic says WORK, production video/Gateway confirmation does not)");
        sb.AppendLine($"- **Legacy false BROKEN**: {falseBrokenCount} candidates (production flow confirms WORK, legacy heuristic does not)");
        var durations = results.Select(r => r.CandidateDurationMs).Order().ToArray();
        if (durations.Length > 0)
        {
            long Percentile(double p) => durations[Math.Clamp((int)Math.Ceiling(p * durations.Length) - 1, 0, durations.Length - 1)];
            sb.AppendLine($"- **Candidate duration p50 / p95**: {Percentile(0.50) / 1000d:F2}s / {Percentile(0.95) / 1000d:F2}s");
            int firstWork = results.FindIndex(r => r.ProductionWork);
            sb.AppendLine(firstWork >= 0
                ? $"- **Time to first production WORK**: {results.Take(firstWork + 1).Sum(r => r.CandidateDurationMs) / 1000d:F2}s (candidate {results[firstWork].StrategyId})"
                : "- **Time to first production WORK**: not reached in this run");
            sb.AppendLine($"- **Full scan candidate time**: {durations.Sum() / 1000d:F2}s (excludes baseline/setup overhead)");
        }
        sb.AppendLine($"- **Dataset Integrity**: 100% single controlled run dataset without mixing prior runs.");

        string reportText = sb.ToString();
        _output.WriteLine("\n" + reportText);

        string reportPath = Path.Combine(AppPaths.ProjectRoot, "GX_39_PARITY_VERIFICATION_REPORT.md");
        if (!string.IsNullOrEmpty(Path.GetDirectoryName(reportPath)))
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        File.WriteAllText(reportPath, reportText);

        Assert.Equal(39, results.Count);
        Assert.Equal(39, startedCount);
    }

    [LiveNetworkFact]
    public async Task Run_Five_FastPick_TTFW_Samples()
    {
        var strategies = ReferenceStrategyCatalog.All;
        Assert.Equal(39, strategies.Count);
        var byId = strategies.ToDictionary(strategy => strategy.Id, StringComparer.Ordinal);
        var orderedPresets = MainViewModel.BuildFastPickOrder(
            strategies.Select(strategy => strategy.ToPreset()).ToList(), AutoScope.Both.GoalHosts());
        var orderedStrategies = orderedPresets
            .Select(preset => byId.TryGetValue(preset.ReferenceId ?? "", out var strategy)
                ? strategy
                : throw new InvalidOperationException($"Fast Pick preset '{preset.Name}' has no reference strategy."))
            .ToList();
        Assert.NotEmpty(orderedStrategies);

        var trials = new List<FastPickTrial>(5);
        for (int sample = 1; sample <= 5; sample++)
        {
            long elapsedMs = 0;
            int candidatesTried = 0;
            string? firstWorkStrategy = null;
            string lastDetail = "No candidate produced verified WORK.";

            foreach (var strategy in orderedStrategies)
            {
                var attempt = await EvaluateApplicationFlowCandidateAsync(strategy);
                candidatesTried++;
                elapsedMs += attempt.ElapsedMs;
                lastDetail = attempt.Detail;
                if (!attempt.ProductionWork) continue;

                firstWorkStrategy = strategy.Id;
                break;
            }

            trials.Add(new FastPickTrial(sample, candidatesTried,
                firstWorkStrategy is null ? null : elapsedMs, firstWorkStrategy, lastDetail));
            _output.WriteLine(firstWorkStrategy is null
                ? $"[FAST PICK SAMPLE {sample}] NO_WORK after {candidatesTried}/{orderedStrategies.Count}; last={lastDetail}"
                : $"[FAST PICK SAMPLE {sample}] first verified WORK={firstWorkStrategy} after {elapsedMs / 1000d:F2}s ({candidatesTried} candidate(s))");
        }

        var successfulTimes = trials.Where(trial => trial.TimeToFirstWorkMs.HasValue)
            .Select(trial => trial.TimeToFirstWorkMs!.Value).Order().ToArray();
        long Percentile(double p) => successfulTimes[Math.Clamp((int)Math.Ceiling(p * successfulTimes.Length) - 1, 0, successfulTimes.Length - 1)];

        var report = new StringBuilder();
        report.AppendLine("# Five live Fast Pick time-to-first-WORK samples");
        report.AppendLine();
        report.AppendLine("Candidates follow `MainViewModel.BuildFastPickOrder` for YouTube + Discord. Each WORK requires canonical targets, a 2 MiB YouTube sample, and Discord Gateway Hello. Timing starts at candidate launch and includes candidate cleanup; baseline/setup is reported separately by the exhaustive 39-candidate benchmark.");
        report.AppendLine();
        report.AppendLine("| Sample | Candidates tried | Time to first verified WORK | Strategy | Result detail |");
        report.AppendLine("|---:|---:|---:|---|---|");
        foreach (var trial in trials)
            report.AppendLine($"| {trial.Sample} | {trial.CandidatesTried}/{orderedStrategies.Count} | {(trial.TimeToFirstWorkMs.HasValue ? $"{trial.TimeToFirstWorkMs.Value / 1000d:F2}s" : "NO_WORK")} | {trial.FirstWorkStrategy ?? "—"} | {trial.Detail} |");
        report.AppendLine();
        report.AppendLine($"- **Completed samples**: {trials.Count}");
        report.AppendLine($"- **Samples with verified WORK**: {successfulTimes.Length}/{trials.Count}");
        if (successfulTimes.Length > 0)
        {
            report.AppendLine($"- **TTFW p50 / p95**: {Percentile(0.50) / 1000d:F2}s / {Percentile(0.95) / 1000d:F2}s (nearest-rank over {successfulTimes.Length} successful sample(s))");
            report.AppendLine("- **Verdict source**: production WORK requires canonical target responses, a 2 MiB YouTube sample, and Discord Gateway Hello; HTTP-only responses cannot produce WORK.");
        }
        else
        {
            report.AppendLine("- **TTFW p50 / p95**: unavailable; no sample reached verified WORK.");
        }

        string reportPath = Path.Combine(AppPaths.ProjectRoot, "GX_TTFW_FIVE_SAMPLE_REPORT.md");
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        File.WriteAllText(reportPath, report.ToString());
        _output.WriteLine(report.ToString());
        Assert.Equal(5, trials.Count);
    }

    [LiveNetworkFact]
    public async Task Run_Disputed_Strategy_Fresh_Application_Flow_Rechecks()
    {
        string[] disputedIds = ["GX-C01", "GX-C21", "GX-C25"];
        var strategies = ReferenceStrategyCatalog.All.ToDictionary(strategy => strategy.Id, StringComparer.Ordinal);
        var rows = new List<(string StrategyId, int Sample, StrategyApplicationAttempt Attempt)>();

        foreach (string strategyId in disputedIds)
        {
            Assert.True(strategies.TryGetValue(strategyId, out var strategy), $"Missing strategy {strategyId}.");
            for (int sample = 1; sample <= 3; sample++)
            {
                var attempt = await EvaluateApplicationFlowCandidateAsync(strategy!);
                rows.Add((strategyId, sample, attempt));
                _output.WriteLine($"[{strategyId} RECHECK {sample}/3] ready={attempt.EngineStarted}; canonical={attempt.CanonicalTargetsPass}; productionWORK={attempt.ProductionWork}; {attempt.ElapsedMs / 1000d:F2}s; {attempt.Detail}");
            }
        }

        var report = new StringBuilder();
        report.AppendLine("# Fresh application-flow rechecks for disputed strategies");
        report.AppendLine();
        report.AppendLine("Three fresh engine sessions per strategy. Each attempt creates new probes after WinDivert readiness. `WORK` requires canonical target responses, YouTube video bytes, and Discord Gateway Hello; otherwise it is not promoted to WORK.");
        report.AppendLine();
        report.AppendLine("| Strategy | Sample | WinDivert ready | Canonical targets | Production WORK | Duration | Detail |");
        report.AppendLine("|---|---:|:---:|:---:|:---:|---:|---|");
        foreach (var row in rows)
            report.AppendLine($"| {row.StrategyId} | {row.Sample} | {row.Attempt.EngineStarted} | {row.Attempt.CanonicalTargetsPass} | {row.Attempt.ProductionWork} | {row.Attempt.ElapsedMs / 1000d:F2}s | {row.Attempt.Detail} |");

        report.AppendLine();
        foreach (string strategyId in disputedIds)
        {
            var strategyRows = rows.Where(row => row.StrategyId == strategyId).Select(row => row.Attempt).ToArray();
            report.AppendLine($"- **{strategyId}**: ready {strategyRows.Count(attempt => attempt.EngineStarted)}/3; canonical pass {strategyRows.Count(attempt => attempt.CanonicalTargetsPass)}/3; verified WORK {strategyRows.Count(attempt => attempt.ProductionWork)}/3.");
        }

        string reportPath = Path.Combine(AppPaths.ProjectRoot, "GX_DISPUTED_STRATEGY_RECHECKS.md");
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        File.WriteAllText(reportPath, report.ToString());
        _output.WriteLine(report.ToString());

        Assert.Equal(disputedIds.Length * 3, rows.Count);
        Assert.All(rows, row => Assert.True(row.Attempt.EngineStarted, $"{row.StrategyId} sample {row.Sample} failed WinDivert readiness: {row.Attempt.Detail}"));
    }

    private static async Task<StrategyApplicationAttempt> EvaluateApplicationFlowCandidateAsync(ReferenceStrategy strategy)
    {
        var timer = Stopwatch.StartNew();
        using var runner = new ProbeEngineRunner();
        bool started = false;
        bool targetsPass = false;
        bool work = false;
        string detail = "Engine did not start.";

        try
        {
            var args = EngineService.BuildArguments(strategy.ToPreset(), null, gameFilter: false,
                bypassAll: true, disableQuic: true, forLaunch: true);
            runner.Start(args);
            await runner.WaitReadyAsync(CancellationToken.None);
            if (!runner.IsReady)
            {
                string firstDiagnostics = runner.DiagnosticOutput;
                runner.Stop();
                await Task.Delay(1000);
                runner.Start(args);
                await runner.WaitReadyAsync(CancellationToken.None);
                if (!runner.IsReady)
                {
                    detail = $"Engine startup failed after one retry: first={firstDiagnostics}; retry={runner.DiagnosticOutput}";
                }
            }

            if (runner.IsReady)
            {
                started = true;
                var (yt, video, image, discord, gateway) = await ProbeAllEndpointsAsync();
                targetsPass = CanonicalTargetsPass(yt, video, image, discord, gateway);
                if (!targetsPass)
                {
                    detail = "Canonical HTTP target checks did not pass.";
                }
                else
                {
                    var flows = await ApplicationFlowProbe.CheckAsync(AutoScope.Both, CancellationToken.None);
                    work = flows.Passes(AutoScope.Both);
                    detail = flows.Summary;
                }
            }
        }
        catch (Exception ex)
        {
            detail = $"Candidate probe error: {ex.Message}";
        }
        finally
        {
            runner.Stop();
            await Task.Delay(400);
            timer.Stop();
        }

        return new(started, targetsPass, work, detail, timer.ElapsedMilliseconds);
    }

    private static string GetActiveInterfaceName()
    {
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                                     && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                                     && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                                     && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase));
            return nic != null ? $"{nic.Name} ({nic.Description})" : "Unknown Active Interface";
        }
        catch
        {
            return "Ethernet";
        }
    }

    private static string GetCurlVersion()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "curl.exe",
                Arguments = "-V",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                string text = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(3000);
                return text;
            }
        }
        catch { }
        return "curl.exe -V could not be read";
    }

    private static async Task<((bool ok, string code, int exitCode) yt,
                               (bool ok, string code, int exitCode) vid,
                               (bool ok, string code, int exitCode) img,
                               (bool ok, string code, int exitCode) dc,
                               (bool ok, string code, int exitCode) gat)> ProbeAllEndpointsAsync()
    {
        var yt = await RunCurlProbeAsync("https://www.youtube.com/");
        var vid = await RunCurlProbeAsync("https://redirector.googlevideo.com/report_mapping");
        var img = await RunCurlProbeAsync("https://i.ytimg.com/");
        var dc = await RunCurlProbeAsync("https://discord.com/api/v10/gateway");
        var gat = await RunCurlProbeAsync("https://gateway.discord.gg/?v=10&encoding=json");
        return (yt, vid, img, dc, gat);
    }

    private static bool CanonicalTargetsPass(
        (bool ok, string code, int exitCode) yt,
        (bool ok, string code, int exitCode) vid,
        (bool ok, string code, int exitCode) img,
        (bool ok, string code, int exitCode) dc,
        (bool ok, string code, int exitCode) gat) =>
        yt.ok && Canonical5ProbeService.IsExpectedTargetResponse("www.youtube.com", yt.code) &&
        vid.ok && Canonical5ProbeService.IsExpectedTargetResponse("redirector.googlevideo.com", vid.code) &&
        img.ok && Canonical5ProbeService.IsExpectedTargetResponse("i.ytimg.com", img.code) &&
        dc.ok && Canonical5ProbeService.IsExpectedTargetResponse("discord.com", dc.code) &&
        gat.ok && Canonical5ProbeService.IsExpectedTargetResponse("gateway.discord.gg", gat.code);

    private static async Task<(bool ok, string code, int exitCode)> RunCurlProbeAsync(string url)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "curl.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        psi.ArgumentList.Add("-4");
        psi.ArgumentList.Add("--noproxy");
        psi.ArgumentList.Add("*");
        psi.ArgumentList.Add("--ssl-revoke-best-effort");
        psi.ArgumentList.Add("-L");
        psi.ArgumentList.Add("-sS");
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("NUL");
        psi.ArgumentList.Add("--connect-timeout");
        psi.ArgumentList.Add("5");
        psi.ArgumentList.Add("--max-time");
        psi.ArgumentList.Add("7");
        psi.ArgumentList.Add("-w");
        psi.ArgumentList.Add("%{http_code}");
        psi.ArgumentList.Add(url);

        try
        {
            using var proc = new Process { StartInfo = psi };
            proc.Start();

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            await proc.WaitForExitAsync(cts.Token);
            string code = (await stdoutTask).Trim();
            int exitCode = proc.ExitCode;
            bool ok = exitCode == 0 && code.Length >= 3 && code != "000";
            return (ok, code, exitCode);
        }
        catch
        {
            return (false, "000", -1);
        }
    }

}
