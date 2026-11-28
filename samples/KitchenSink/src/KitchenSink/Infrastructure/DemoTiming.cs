namespace KitchenSink.Infrastructure;

/// <summary>Scales the demo's simulated latency. Tests set Demo:DelayScale to a small value; the UI keeps its real timings.</summary>
public sealed class DemoTiming(double scale = 1)
{
    public TimeSpan Scale(TimeSpan value) =>
        TimeSpan.FromTicks(Math.Max(1, (long)(value.Ticks * scale)));

    public Task DelayAsync(TimeSpan value, CancellationToken cancellationToken) =>
        Task.Delay(Scale(value), cancellationToken);

    public Task DelayAsync(int milliseconds, CancellationToken cancellationToken) =>
        DelayAsync(TimeSpan.FromMilliseconds(milliseconds), cancellationToken);
}
