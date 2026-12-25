using System.Collections.Concurrent;

namespace Company.Worker.Health;

/// <summary>Each processing loop reports in here; the liveness check reads it.</summary>
public sealed class Heartbeat(TimeProvider clock)
{
    private readonly ConcurrentDictionary<int, DateTimeOffset> beats = new();

    public void Beat(int loop) => beats[loop] = clock.GetUtcNow();

    /// <summary>The loops that have not reported in for longer than <paramref name="limit"/>, with how long ago they last did.</summary>
    public IReadOnlyList<(int Loop, TimeSpan Silent)> SilentLongerThan(TimeSpan limit)
    {
        var now = clock.GetUtcNow();
        return [.. beats.Select(b => (b.Key, now - b.Value)).Where(b => b.Item2 > limit).OrderBy(b => b.Key)];
    }

    public int Loops => beats.Count;
}
