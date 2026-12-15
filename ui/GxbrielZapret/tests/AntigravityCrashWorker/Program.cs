using System;
using System.IO;
using System.Threading;
using GxbrielZapret.Services.Platform;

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
