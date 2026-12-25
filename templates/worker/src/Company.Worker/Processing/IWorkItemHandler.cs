namespace Company.Worker.Processing;

/// <summary>Your business logic: one item at a time. Throw to fail an attempt; honour the token to stop early on shutdown.</summary>
public interface IWorkItemHandler
{
    Task HandleAsync(WorkItem item, CancellationToken cancellationToken);
}

/// <summary>Thrown for failures that retrying cannot fix (bad data): the item is dead-lettered at once.</summary>
public sealed class PermanentFailureException(string message) : Exception(message);

/// <summary>The sample handler: logs the payload. Replace it.</summary>
internal sealed partial class LoggingWorkItemHandler(ILogger<LoggingWorkItemHandler> logger, TimeProvider clock) : IWorkItemHandler
{
    public async Task HandleAsync(WorkItem item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.Payload))
        {
            throw new PermanentFailureException("The payload is empty.");
        }

        await Task.Delay(TimeSpan.FromMilliseconds(50), clock, cancellationToken); // stands in for real I/O
        LogHandled(item.Id, item.Payload.Length);
    }

    [LoggerMessage(LogLevel.Information, "Handled {WorkItemId} ({PayloadLength} characters)")]
    private partial void LogHandled(string workItemId, int payloadLength);
}
