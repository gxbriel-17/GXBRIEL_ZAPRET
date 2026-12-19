using System.Text.Json;

namespace GxbrielZapret.Services.Network;

internal sealed record PoeTcpStatistics(int Attempts, int Failures, double? MedianMs,
    double? P95Ms, double? JitterMs, int Spikes500, int Spikes1000, int Spikes2000)
{
    internal static PoeTcpStatistics Calculate(IReadOnlyList<Poe2ProbeSample> samples)
    {
        var chronological = samples.Where(s => s.Succeeded).Select(s => (double)s.LatencyMs).ToArray();
        var sorted = chronological.Order().ToArray();
        double? Percentile(double p) => sorted.Length == 0 ? null :
            sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];
        int Spikes(int threshold) => chronological.Count(x => x >= threshold);
        return new(samples.Count, samples.Count - chronological.Length, Percentile(.5),
            sorted.Length >= 20 ? Percentile(.95) : null,
            chronological.Length >= 2 ? chronological.Zip(chronological.Skip(1), (a, b) => Math.Abs(b - a)).Average() : null,
            Spikes(500), Spikes(1000), Spikes(2000));
    }

    internal static string Export(IReadOnlyList<Poe2ProbeSample> samples, bool instance)
    {
        // Exclude addresses and exception messages from the exported report.
        return JsonSerializer.Serialize(new
        {
            Source = "TCP connect",
            Target = instance ? "instance" : "login",
            Limitation = "TCP connect time does not measure in-game RTT or packet loss.",
            Statistics = Calculate(samples),
            Samples = samples.Select(s => new { s.Timestamp, s.Succeeded, LatencyMs = s.Succeeded ? (long?)s.LatencyMs : null })
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
