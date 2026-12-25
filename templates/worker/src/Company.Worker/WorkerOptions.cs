using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Company.Worker;

/// <summary>Settings for the processing loop, from the "Worker" section. Checked at startup: a bad value stops the host before it takes any work.</summary>
public sealed class WorkerOptions
{
    public const string Section = "Worker";

    /// <summary>How many items are processed at once.</summary>
    [Range(1, 64)]
    public int MaxConcurrency { get; set; } = 4;

    /// <summary>Attempts per item, including the first, before it is dead-lettered.</summary>
    [Range(1, 20)]
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Delay before the first retry; doubled for each later one.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>On shutdown, how long in-flight items may run before they are cancelled and handed back to the queue.</summary>
    public TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The liveness check fails when a processing loop has not reported in for this long.</summary>
    public TimeSpan StuckAfter { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Optional. How long one attempt at an item may run before its token is cancelled; the attempt then counts as a
    /// failure and is retried or dead-lettered like one. Unset: no limit. It only stops handlers that honour the token.
    /// </summary>
    public TimeSpan? AttemptTimeout { get; set; }
}

/// <summary>Rules data annotations cannot express. Registered with ValidateOnStart.</summary>
internal sealed class WorkerOptionsValidator(IOptions<HostOptions> host) : IValidateOptions<WorkerOptions>
{
    public ValidateOptionsResult Validate(string? name, WorkerOptions options)
    {
        var failures = new List<string>();
        if (options.RetryBaseDelay <= TimeSpan.Zero || options.RetryBaseDelay > TimeSpan.FromMinutes(5))
        {
            failures.Add($"Worker:RetryBaseDelay must be between 0 and 5 minutes, not {options.RetryBaseDelay}.");
        }

        if (options.StuckAfter < TimeSpan.FromSeconds(5))
        {
            failures.Add($"Worker:StuckAfter must be at least 5 seconds, not {options.StuckAfter}.");
        }

        // A legitimate attempt must end before the liveness check would call the loop stuck.
        if (options.AttemptTimeout is { } timeout && (timeout <= TimeSpan.Zero || timeout >= options.StuckAfter))
        {
            failures.Add($"Worker:AttemptTimeout ({timeout}) must be positive and shorter than Worker:StuckAfter ({options.StuckAfter}).");
        }

        // Draining must finish before the host gives up waiting, or shutdown cuts in-flight work off uncleanly.
        if (options.DrainTimeout <= TimeSpan.Zero || options.DrainTimeout >= host.Value.ShutdownTimeout)
        {
            failures.Add($"Worker:DrainTimeout ({options.DrainTimeout}) must be positive and shorter than the host's ShutdownTimeout ({host.Value.ShutdownTimeout}).");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
