namespace GxbrielZapret.Services.Engine;

/// <summary>Overrides wssize only in explicitly scoped YouTube TCP TLS profiles.</summary>
internal static class YouTubeWindowSize
{
    internal static IReadOnlyList<string> Apply(IReadOnlyList<string> args, bool? enabled)
    {
        if (!enabled.HasValue) return args;
        var result = new List<string>();
        var block = new List<string>();

        void Flush()
        {
            bool youtube = block.Any(a => a.Equals("{HOSTLIST:youtube}", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--hostlist-domains=googlevideo.com", StringComparison.OrdinalIgnoreCase));
            bool tls = block.Any(a => a.StartsWith("--filter-tcp=", StringComparison.Ordinal)) &&
                block.Any(a => a == "--filter-l7=tls");
            bool IsWindow(string a) => a.StartsWith("--lua-desync=wssize:", StringComparison.Ordinal) ||
                a == "--lua-desync=wssize";
            if (youtube && tls)
            {
                if (!enabled.Value) block.RemoveAll(IsWindow);
                else if (!block.Any(IsWindow)) block.Add("--lua-desync=wssize:wsize=1:scale=6");
            }
            result.AddRange(block);
            block.Clear();
        }

        foreach (string arg in args)
        {
            if (arg == "--new")
            {
                Flush();
                result.Add(arg);
            }
            else block.Add(arg);
        }
        Flush();
        return result;
    }
}
