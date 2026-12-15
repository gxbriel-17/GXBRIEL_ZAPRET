using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using GxbrielZapret.Services.Platform;

if (args.Length == 1 && args[0] == "wait")
{
    using var wait = new ManualResetEvent(false);
    wait.WaitOne();
    return 0;
}

if (args.Length == 3 && args[0] == "process-tree")
{
    using var child = Process.Start(new ProcessStartInfo(args[1]) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "wait" } })
        ?? throw new InvalidOperationException("Could not start process-tree helper.");
    using (var pidFile = new FileStream(args[2], FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
    using (var writer = new StreamWriter(pidFile))
        writer.Write(child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    await child.WaitForExitAsync();
    return 0;
}

if (args.Length != 4 || args[0] is not ("apply" or "restore")) return 2;

string operation = args[0];
string target = args[1];
string checkpoint = args[2];
string marker = args[3];
AntigravityPatchEngine.TransactionCheckpointForTests = current =>
{
    if (!string.Equals(current, checkpoint, StringComparison.Ordinal)) return;
    File.WriteAllText(marker, current);
    using var wait = new ManualResetEvent(false);
    wait.WaitOne();
};

if (operation == "apply") AntigravityPatchEngine.Apply(target, "VsCode", default);
else AntigravityPatchEngine.Restore(target, "VsCode", default);
return 0;
