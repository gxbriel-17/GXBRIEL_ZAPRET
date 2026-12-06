namespace GxbrielZapret.Services.Telegram;

internal sealed record BoundedProbeBatchResult<TResult>(TResult? Winner, IReadOnlyList<TResult> Failures)
    where TResult : class;

/// <summary>Runs a small batch of probes concurrently and cancels/disposes results from losers.</summary>
internal static class BoundedProbeBatch
{
    public static async Task<BoundedProbeBatchResult<TResult>> RunAsync<TCandidate, TResult>(
        IReadOnlyList<TCandidate> candidates,
        Func<TCandidate, CancellationToken, Task<TResult>> probe,
        Func<TResult, bool> isWinner,
        Action<TResult> disposeLateWinner,
        CancellationToken cancellationToken)
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(isWinner);
        ArgumentNullException.ThrowIfNull(disposeLateWinner);

        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new List<Task<TResult>>(candidates.Count);
        var failures = new List<TResult>(candidates.Count);
        var probeErrors = new List<Exception>();
        bool drainOwnsCts = false;

        try
        {
            foreach (var candidate in candidates)
                pending.Add(probe(candidate, linkedCts.Token));

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);

                TResult outcome;
                try
                {
                    outcome = await finished.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
                {
                    continue;
                }
                catch (Exception ex)
                {
                    probeErrors.Add(ex);
                    continue;
                }

                if (isWinner(outcome))
                {
                    linkedCts.Cancel();
                    _ = DrainAndDisposeAsync(pending, isWinner, disposeLateWinner, linkedCts);
                    drainOwnsCts = true;
                    return new BoundedProbeBatchResult<TResult>(outcome, failures);
                }

                failures.Add(outcome);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (probeErrors.Count > 0)
                throw new AggregateException("One or more probes failed unexpectedly.", probeErrors);

            return new BoundedProbeBatchResult<TResult>(null, failures);
        }
        catch
        {
            linkedCts.Cancel();
            _ = DrainAndDisposeAsync(pending, isWinner, disposeLateWinner, linkedCts);
            drainOwnsCts = true;
            throw;
        }
        finally
        {
            if (!drainOwnsCts)
                linkedCts.Dispose();
        }
    }

    private static async Task DrainAndDisposeAsync<TResult>(
        IEnumerable<Task<TResult>> pending,
        Func<TResult, bool> isWinner,
        Action<TResult> disposeLateWinner,
        CancellationTokenSource linkedCts)
        where TResult : class
    {
        try
        {
            foreach (var task in pending)
            {
                try
                {
                    var result = await task.ConfigureAwait(false);
                    if (isWinner(result))
                        disposeLateWinner(result);
                }
                catch
                {
                    // Observe faults and cancellations from probes that lost the race.
                }
            }
        }
        finally
        {
            linkedCts.Dispose();
        }
    }
}
