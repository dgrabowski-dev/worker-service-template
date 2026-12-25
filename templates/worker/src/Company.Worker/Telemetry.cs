using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Company.Worker;

/// <summary>The traces and metrics this worker emits. Names are what you search for in your observability tool.</summary>
public sealed class Telemetry : IDisposable
{
    public const string Name = "Company.Worker";

    private readonly Meter meter;

    public Telemetry(IMeterFactory meters)
    {
        meter = meters.Create(Name);
        Processed = meter.CreateCounter<long>("worker.items.processed", "{item}", "Items handled successfully.");
        Retried = meter.CreateCounter<long>("worker.items.retried", "{item}", "Failed attempts that will be retried.");
        DeadLettered = meter.CreateCounter<long>("worker.items.dead_lettered", "{item}", "Items that failed every attempt.");
        Abandoned = meter.CreateCounter<long>("worker.items.abandoned", "{item}", "Items handed back to the queue at shutdown.");
        Duration = meter.CreateHistogram<double>("worker.item.duration", "s", "Time to handle one item, all attempts included.");
    }

    public static ActivitySource Source { get; } = new(Name);

    public Counter<long> Processed { get; }

    public Counter<long> Retried { get; }

    public Counter<long> DeadLettered { get; }

    public Counter<long> Abandoned { get; }

    public Histogram<double> Duration { get; }

    public void Dispose() => meter.Dispose();
}
