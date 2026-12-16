using System.IO;
using System.Net;
using System.Text.RegularExpressions;

namespace GxbrielZapret.Services.Network;

internal static class PoeInstanceEndpoint
{
    private static readonly Regex Connection = new(@"Connecting to instance server at\s+(?<ip>\[[0-9a-fA-F:]+\]|[0-9.]+):(?<port>\d{1,5})(?:\s|$)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static IPEndPoint? Parse(string line)
    {
        if (line.Length > 8192) return null;
        var match = Connection.Match(line);
        if (!match.Success || !IPAddress.TryParse(match.Groups["ip"].Value.Trim('[', ']'), out var ip)
            || !int.TryParse(match.Groups["port"].Value, out int port) || port is < 1 or > 65535)
            return null;
        return new IPEndPoint(ip, port);
    }

    // Read only a bounded tail. A missing or concurrently rotated log is normal.
    public static IPEndPoint? ReadLatest(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, file.Length - 256 * 1024);
            file.Position = start;
            using var reader = new StreamReader(file);
            if (start > 0) reader.ReadLine();
            IPEndPoint? latest = null;
            while (reader.ReadLine() is { } line)
                if (Parse(line) is { } endpoint) latest = endpoint;
            return latest;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
