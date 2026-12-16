using System.Diagnostics;
using System.IO;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityProcessIntegrationTests
{
    [Fact]
    public async Task TerminateClosesSelectedInstallationAndItsChildOnly()
    {
        if (!OperatingSystem.IsWindows()) return;
        string temporary = Path.Combine(Path.GetTempPath(), "gx-process-test-" + Guid.NewGuid().ToString("N"));
        string selected = Path.Combine(temporary, "selected");
        string other = Path.Combine(temporary, "other");
        string server = Path.Combine(selected, "resources", "bin", "language_server.exe");
        var owned = new List<Process>();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(server)!);
            Directory.CreateDirectory(other);
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            string app = Path.Combine(selected, "Antigravity.exe");
            string unrelated = Path.Combine(other, "Antigravity.exe");
            File.Copy(cmd, app);
            File.Copy(cmd, server);
            File.Copy(cmd, unrelated);

            Process Start(string path, string arguments)
            {
                var process = Process.Start(new ProcessStartInfo(path, arguments)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                }) ?? throw new InvalidOperationException("Не удалось запустить тестовый процесс.");
                owned.Add(process);
                return process;
            }

            var otherProcess = Start(unrelated, "/d /q /k");
            var parent = Start(app, $"/d /q /k start \"\" /b \"{server}\" /d /q /k");
            Process? child = null;
            for (int attempt = 0; attempt < 50 && child is null; attempt++)
            {
                foreach (var candidate in Process.GetProcessesByName("language_server"))
                {
                    try
                    {
                        if (string.Equals(candidate.MainModule?.FileName, server, StringComparison.OrdinalIgnoreCase))
                        { child = candidate; owned.Add(candidate); }
                        else candidate.Dispose();
                    }
                    catch (System.ComponentModel.Win32Exception) { candidate.Dispose(); }
                    catch (InvalidOperationException) { candidate.Dispose(); }
                }
                if (child is null) await Task.Delay(100);
            }
            Assert.NotNull(child);
            await AntigravityProcesses.TerminateAsync(selected, CancellationToken.None);
            Assert.True(parent.HasExited);
            Assert.True(child!.HasExited);
            Assert.False(otherProcess.HasExited);
        }
        finally
        {
            // A child can start just after the discovery timeout. Clean up only the exact fixture path.
            foreach (var candidate in Process.GetProcessesByName("language_server"))
            {
                using (candidate)
                {
                    try
                    {
                        if (string.Equals(candidate.MainModule?.FileName, server, StringComparison.OrdinalIgnoreCase))
                        { candidate.Kill(); candidate.WaitForExit(5000); }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
            foreach (var process in owned)
            {
                try { if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); } }
                catch (InvalidOperationException) { }
                finally { process.Dispose(); }
            }
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }
}
