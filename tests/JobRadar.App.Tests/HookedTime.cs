using JobRadar.Sources.Tests;

namespace JobRadar.App.Tests;

/// <summary>A manual clock that can call a test back each time it's read.</summary>
internal sealed class HookedTime : TimeProvider
{
    private readonly ManualTime _inner = new();

    public Action? OnRead { get; set; }

    public override long TimestampFrequency => _inner.TimestampFrequency;

    public void Advance(TimeSpan by) => _inner.Advance(by);

    public override long GetTimestamp() => _inner.GetTimestamp();

    public override DateTimeOffset GetUtcNow()
    {
        OnRead?.Invoke();
        return _inner.GetUtcNow();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => _inner.CreateTimer(callback, state, dueTime, period);
}
