using JobRadar.Sources.Http;

namespace JobRadar.Sources.Tests;

public sealed class HostRateLimiterTests
{
    private static readonly TimeSpan _realLimit = TimeSpan.FromSeconds(5);

    private readonly ManualTime _time = new();
    private readonly HostRateLimiter _limiter;

    public HostRateLimiterTests() => _limiter = new HostRateLimiter(_time);

    [Fact]
    public async Task StartsOnOneHostAreSpacedButOtherHostsDontWait()
    {
        (await Acquire("api.example.com", 2)).Dispose();
        var second = Acquire("api.example.com", 2);
        await ManualTime.Until(() => _time.PendingTimers == 1);

        var otherHost = Acquire("cdn.example.com", 2);
        Assert.True(otherHost.IsCompletedSuccessfully);
        (await otherHost).Dispose();

        _time.Advance(TimeSpan.FromSeconds(0.49));
        Assert.Equal(1, _time.PendingTimers);
        _time.Advance(TimeSpan.FromSeconds(0.01));
        (await second.WaitAsync(_realLimit, TestContext.Current.CancellationToken)).Dispose();
    }

    [Fact]
    public async Task OnlyOneRequestPerHostIsInFlight()
    {
        var first = await Acquire("api.example.com", 5);
        var second = Acquire("api.example.com", 5);
        _time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);

        first.Dispose();
        (await second.WaitAsync(_realLimit, TestContext.Current.CancellationToken)).Dispose();
    }

    [Fact]
    public async Task TheSlowestRateForAHostWins()
    {
        (await Acquire("api.example.com", 2)).Dispose();

        // 0.5 rps: two seconds, not half a second.
        var slow = Acquire("api.example.com", 0.5);
        await ManualTime.Until(() => _time.PendingTimers == 1);
        _time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.Equal(1, _time.PendingTimers);
        _time.Advance(TimeSpan.FromSeconds(1.5));
        (await slow.WaitAsync(_realLimit, TestContext.Current.CancellationToken)).Dispose();

        // A later 2 rps request still waits the slow interval.
        var fast = Acquire("api.example.com", 2);
        await ManualTime.Until(() => _time.PendingTimers == 1);
        _time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.Equal(1, _time.PendingTimers);
        _time.Advance(TimeSpan.FromSeconds(1.5));
        (await fast.WaitAsync(_realLimit, TestContext.Current.CancellationToken)).Dispose();
    }

    [Fact]
    public async Task CancellingAWaiterDoesNotBlockTheNextOne()
    {
        // Cancelled while another request is in flight: it took nothing, so it releases nothing.
        var held = await Acquire("api.example.com", 1);
        using (var cancel = new CancellationTokenSource())
        {
            var waiter = _limiter.AcquireAsync("api.example.com", 1, cancel.Token);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        }

        held.Dispose();

        // Cancelled during the spacing delay: its turn is handed back.
        using (var cancel = new CancellationTokenSource())
        {
            var waiter = _limiter.AcquireAsync("api.example.com", 1, cancel.Token);
            await ManualTime.Until(() => _time.PendingTimers == 1);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        }

        _time.Advance(TimeSpan.FromSeconds(1));
        (await Acquire("api.example.com", 1).WaitAsync(_realLimit, TestContext.Current.CancellationToken)).Dispose();
    }

    private Task<IDisposable> Acquire(string host, double rps) => _limiter.AcquireAsync(host, rps, TestContext.Current.CancellationToken);
}
