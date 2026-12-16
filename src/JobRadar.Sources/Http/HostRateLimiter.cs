using System.Collections.Concurrent;

namespace JobRadar.Sources.Http;

/// <summary>
/// Spaces requests per host: one in flight at a time, and starts at least 1/rps seconds apart.
/// The rate is fixed, and when definitions on one host ask for different rates the slowest
/// wins; the adaptive per-site limiter comes in v0.2.0. Use one instance for the whole app.
/// </summary>
public sealed class HostRateLimiter(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    // One entry per host ever asked for. Only hosts listed in definitions reach here (requests
    // and redirects must pass the allowed-host check first), so the map stays that small.
    private readonly ConcurrentDictionary<string, HostState> _hosts = new(StringComparer.Ordinal);

    /// <summary>Waits for the host's turn and returns a lease; dispose it when the request is done.</summary>
    public async Task<IDisposable> AcquireAsync(string host, double rps, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        if (!double.IsFinite(rps) || rps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rps), rps, "The rate must be a positive number.");
        }

        var state = _hosts.GetOrAdd(host, _ => new HostState());
        // A cancelled wait here takes nothing, so it releases nothing.
        await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            state.SlowestRps = Math.Min(state.SlowestRps, rps);
            if (state.LastStart is { } last)
            {
                var wait = TimeSpan.FromSeconds(1 / state.SlowestRps) - _time.GetElapsedTime(last);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
                }
            }

            state.LastStart = _time.GetTimestamp();
            return new Lease(state.Gate);
        }
        catch
        {
            state.Gate.Release();
            throw;
        }
    }

    private sealed class HostState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        // Read and written only while holding Gate.
        public double SlowestRps { get; set; } = double.MaxValue;

        public long? LastStart { get; set; }
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
