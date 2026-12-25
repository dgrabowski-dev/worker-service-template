using System.Collections.Concurrent;
using Company.Worker.Processing;

namespace Company.Worker.Tests;

/// <summary>A handler whose behaviour each test scripts per item id.</summary>
internal sealed class TestHandler : IWorkItemHandler
{
    public ConcurrentDictionary<string, int> Attempts { get; } = new();

    public ConcurrentDictionary<string, Func<int, CancellationToken, Task>> Behaviour { get; } = new();

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task HandleAsync(WorkItem item, CancellationToken cancellationToken)
    {
        var attempt = Attempts.AddOrUpdate(item.Id, 1, (_, n) => n + 1);
        Started.TrySetResult();
        if (Behaviour.TryGetValue(item.Id, out var behaviour))
        {
            await behaviour(attempt, cancellationToken);
        }
    }
}
