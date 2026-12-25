namespace Company.Worker.Processing;

/// <summary>Development only: puts an item on the in-memory queue every second so there is something to watch.</summary>
internal sealed class DemoProducer(InMemoryWorkSource queue, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var number = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            number++;
            var payload = number % 10 == 0 ? "" : $"Demo message {number}"; // every tenth is bad, to show dead-lettering
            await queue.EnqueueAsync(new WorkItem($"demo-{number}", payload), stoppingToken);
        }
    }
}
