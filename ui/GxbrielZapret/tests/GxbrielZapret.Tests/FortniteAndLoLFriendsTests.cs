using System.IO;
using System.Security.Authentication;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class FortniteAndLoLFriendsTests
{
    private sealed class TempRuntime : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "gx-fn-lol-" + Guid.NewGuid().ToString("N"));
        private readonly string? _oldProgramData = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_PROGRAMDATA_ROOT");
        private readonly string? _oldAppData = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");

        public TempRuntime()
        {
            Directory.CreateDirectory(_root);
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_PROGRAMDATA_ROOT", _root);
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", _root);
            AppPaths.ResetSystemRuntimeDirCache();
            AppPaths.ResetEngineDirCache();
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_PROGRAMDATA_ROOT", _oldProgramData);
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", _oldAppData);
            AppPaths.ResetSystemRuntimeDirCache();
            AppPaths.ResetEngineDirCache();
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void FortniteDirectProtection_ProtectsEpicAndAntiCheatByDefault()
    {
        using var scope = new TempRuntime();
        new HostlistService();
        var preset = ReferenceStrategyCatalog.All[0].ToPreset();

        var args = EngineService.BuildArguments(preset, null, bypassAll: true, fortniteBypass: false, forLaunch: true);

        Assert.DoesNotContain(args, a => a.StartsWith("--wf-tcp-out=", StringComparison.Ordinal) && a.Contains("5222", StringComparison.Ordinal));
        string fortniteDirect = Assert.Single(args, a => a.StartsWith("--hostlist-domains=", StringComparison.Ordinal) && a.Contains("easyanticheat.net", StringComparison.Ordinal));
        Assert.Contains("epicgames.com", fortniteDirect);
        Assert.Contains("fortnite.com", fortniteDirect);
        Assert.Contains("battleye.com", fortniteDirect);
        Assert.DoesNotContain(args, a => a.StartsWith("--hostlist=", StringComparison.Ordinal) && a.Contains("list-fortnite", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FortniteBypass_CoversEpicAndXmpp5222WhileKeepingAntiCheatDirect()
    {
        using var scope = new TempRuntime();
        new HostlistService();
        var preset = ReferenceStrategyCatalog.All[0].ToPreset();

        var args = EngineService.BuildArguments(preset, null, bypassAll: false, fortniteBypass: true, forLaunch: true);

        Assert.Contains(args, a => a.StartsWith("--wf-tcp-out=", StringComparison.Ordinal) && a.Contains("5222", StringComparison.Ordinal));
        string acDirect = Assert.Single(args, a => a.StartsWith("--hostlist-domains=", StringComparison.Ordinal) && a.Contains("easyanticheat.net", StringComparison.Ordinal));
        Assert.Contains("battleye.com", acDirect);
        Assert.DoesNotContain("epicgames.com", acDirect);
        Assert.Contains(args, a => a.StartsWith("--hostlist=", StringComparison.Ordinal) && a.Contains("list-fortnite", StringComparison.OrdinalIgnoreCase));

        string fnList = File.ReadAllText(AppPaths.FortniteHostlistFile);
        Assert.Contains("xmpp-service-prod.ol.epicgames.com", fnList);
        Assert.Contains("account-public-service-prod.ol.epicgames.com", fnList);
        Assert.DoesNotContain("easyanticheat.net", fnList);
    }

    [Fact]
    public void RiotXmppChatBypass_Captures5223AndExcludesChatListFromRiotPassThrough()
    {
        using var scope = new TempRuntime();
        new HostlistService();
        var preset = ReferenceStrategyCatalog.All[0].ToPreset();

        var argsOff = EngineService.BuildArguments(preset, null, riotXmppChatBypass: false, forLaunch: true);
        Assert.DoesNotContain(argsOff, a => a.StartsWith("--wf-tcp-out=", StringComparison.Ordinal) && a.Contains("5223", StringComparison.Ordinal));

        var argsOn = EngineService.BuildArguments(preset, null, riotXmppChatBypass: true, forLaunch: true);
        Assert.Contains(argsOn, a => a.StartsWith("--wf-tcp-out=", StringComparison.Ordinal) && a.Contains("5223", StringComparison.Ordinal));
        Assert.Contains(argsOn, a => a.StartsWith("--hostlist-exclude=", StringComparison.Ordinal) && a.Contains("list-riot-chat", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(argsOn, a => a.StartsWith("--hostlist=", StringComparison.Ordinal) && a.Contains("list-riot-chat", StringComparison.OrdinalIgnoreCase));

        string chatList = File.ReadAllText(AppPaths.RiotChatHostlistFile);
        Assert.Contains("euw1.chat.si.riotgames.com", chatList);
        Assert.Contains("ru1.chat.si.riotgames.com", chatList);
    }

    [Fact]
    public async Task FortniteDiagnostics_ReportsSuccessAndXmppAvailability()
    {
        var service = new FortniteDiagnosticsService(
            tlsProbe: (_, _, _) => Task.FromResult(DiagStatus.Ok),
            reachProbe: (_, _) => Task.FromResult(DiagStatus.Ok),
            xmppProbe: (host, _) => Task.FromResult(new FortniteXmppProbeResult(host, 5222, true, true, 35, "TCP 5222 OK · XMPP WS 443: TLS OK")));

        var report = await service.CheckAsync(CancellationToken.None);

        Assert.True(report.AllReachable);
        Assert.Equal(3, report.PassedCount);
        Assert.True(report.Xmpp.IsReachable);
        Assert.Contains("XMPP", report.Summary);
    }

    [Fact]
    public async Task FortniteDiagnostics_WarnsWhenXmppOrEndpointsFail()
    {
        var service = new FortniteDiagnosticsService(
            tlsProbe: (_, _, _) => Task.FromResult(DiagStatus.Ok),
            reachProbe: (_, _) => Task.FromResult(DiagStatus.Ok),
            xmppProbe: (host, _) => Task.FromResult(new FortniteXmppProbeResult(host, 5222, false, false, 4000, "TCP 5222 таймаут · XMPP WS 443: Timeout")));

        var report = await service.CheckAsync(CancellationToken.None);

        Assert.True(report.AllReachable);
        Assert.False(report.Xmpp.IsReachable);
        Assert.Contains("Обход Fortnite", report.Summary);
    }
}
