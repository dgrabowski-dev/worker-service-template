using System.Threading.Channels;

namespace Company.Worker.Processing;

/// <summary>One unit of work. Replace the payload with your message type.</summary>
public sealed record WorkItem(string Id, string Payload, int DeliveryCount = 1);

/// <summary>
/// Where work comes from. Swap <see cref="InMemoryWorkSource"/> for SQS, Azure Service Bus, RabbitMQ or a database
/// outbox; the processor only needs these four operations, which every broker has under some name.
/// </summary>
public interface IWorkSource
{
    /// <summary>False until the queue can be reached; the readiness check reports it.</summary>
    bool IsReady { get; }

    /// <summary>Waits for the next item. Throws <see cref="OperationCanceledException"/> when stopping.</summary>
    ValueTask<WorkItem> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>The item was handled: remove it for good.</summary>
    ValueTask CompleteAsync(WorkItem item, CancellationToken cancellationToken);

    /// <summary>The item was not finished (shutdown): make it visible again for another worker.</summary>
    ValueTask AbandonAsync(WorkItem item, CancellationToken cancellationToken);

    /// <summary>The item failed every attempt: move it aside for a person to look at.</summary>
    ValueTask DeadLetterAsync(WorkItem item, string reason, CancellationToken cancellationToken);
}

/// <summary>A queue in memory, for local runs and tests. Abandoned items are re-queued; nothing survives a restart.</summary>
public sealed class InMemoryWorkSource : IWorkSource
{
    private readonly Channel<WorkItem> channel = Channel.CreateUnbounded<WorkItem>();
    private readonly List<(WorkItem Item, string Reason)> deadLetters = [];
    private readonly List<WorkItem> completed = [];

    public bool IsReady => true;

    public IReadOnlyList<WorkItem> Completed
    {
        get
        {
            lock (completed)
            {
                return [.. completed];
            }
        }
    }

    public IReadOnlyList<(WorkItem Item, string Reason)> DeadLetters
    {
        get
        {
            lock (deadLetters)
            {
                return [.. deadLetters];
            }
        }
    }

    public int Pending => channel.Reader.Count;

    public ValueTask EnqueueAsync(WorkItem item, CancellationToken cancellationToken = default) => channel.Writer.WriteAsync(item, cancellationToken);

    public ValueTask<WorkItem> ReceiveAsync(CancellationToken cancellationToken) => channel.Reader.ReadAsync(cancellationToken);

    public ValueTask CompleteAsync(WorkItem item, CancellationToken cancellationToken)
    {
        lock (completed)
        {
            completed.Add(item);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask AbandonAsync(WorkItem item, CancellationToken cancellationToken) =>
        channel.Writer.WriteAsync(item with { DeliveryCount = item.DeliveryCount + 1 }, CancellationToken.None);

    public ValueTask DeadLetterAsync(WorkItem item, string reason, CancellationToken cancellationToken)
    {
        lock (deadLetters)
        {
            deadLetters.Add((item, reason));
        }

        return ValueTask.CompletedTask;
    }
}
